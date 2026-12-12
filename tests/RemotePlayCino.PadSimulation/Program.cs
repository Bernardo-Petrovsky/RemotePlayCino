using System.Text.Json;
using System.Diagnostics;

namespace RemotePlay;

internal sealed record SimulatedReading(int Player, int? XInputSlot);
internal sealed record SimulationSnapshot(string Mode,int Created,int XInputConnected,int SimulatedWithXInput,int ExistingXInput,
    SimulatedReading[] Players,string Error,bool LocalSimulation=true);

// This owns only its own targets. It never removes another process's device or changes a driver.
internal sealed class Simulation : IDisposable
{
    private readonly Lock gate=new();
    private readonly List<VirtualPad> pads=[];
    private readonly List<PadState> states=[];
    private string error="";
    private long started;
    private bool disposed;
    internal bool Active { get { lock(gate)return states.Count>0; } }

    // Only virtual Xbox pads: XInput gives slots to the first four, NextSync reads 5-8 from the xusb driver.
    internal void Start(int count)
    {
        if(count is <1 or >8)throw new ArgumentOutOfRangeException(nameof(count));
        lock(gate)
        {
            StopLocked();error="";
            try
            {
                for(int i=0;i<count;i++)
                {
                    pads.Add(new VirtualPad());
                    states.Add(default);
                }
                started=Stopwatch.GetTimestamp();
                TickLocked();
            }
            catch
            {
                StopLocked();throw;
            }
        }
    }

    internal void Tick()
    {
        lock(gate)
        {
            if(disposed)return;
            if(states.Count>0 && Stopwatch.GetElapsedTime(started)>TimeSpan.FromMinutes(15))StopLocked();
            TickLocked();
        }
    }

    private void TickLocked()
    {
        for(int i=0;i<states.Count;i++)
        {
            try { pads[i].Update(states[i]); }
            catch(Exception ex){error=ex.Message;}
        }
    }

    internal void SetA(int player,bool pressed)
    {
        lock(gate)
        {
            if(player<0 || player>=states.Count)return;
            states[player]=states[player] with { Buttons=pressed?(ushort)PadButtons.A:(ushort)0 };
            TickLocked();
        }
    }

    internal SimulationSnapshot Snapshot()
    {
        lock(gate)
        {
            int connected=Enumerable.Range(0,4).Count(slot=>XInput.Poll(slot) is not null);
            var players=Enumerable.Range(0,states.Count).Select(i=>new SimulatedReading(i+1,
                pads[i].Slot is >=0 and var slot?slot+1:null)).ToArray();
            int simulated=players.Count(p=>p.XInputSlot.HasValue);
            return new("Xbox",states.Count,connected,simulated,Math.Max(0,connected-simulated),players,error);
        }
    }

    internal void Stop(){lock(gate)StopLocked();}
    private void StopLocked()
    {
        foreach(var pad in pads)try{pad.Dispose();}catch(Exception ex){error=ex.Message;}
        pads.Clear();states.Clear();started=0;
    }
    public void Dispose(){lock(gate){if(disposed)return;StopLocked();disposed=true;}}
}

internal sealed class SimulationWindow : Form
{
    private readonly Simulation simulation=new();
    private readonly NumericUpDown count=new(){Minimum=1,Maximum=8,Value=8,Width=60};
    private readonly Button create=new(){Text="Crear mandos",AutoSize=true};
    private readonly Button remove=new(){Text="Retirar simulados",AutoSize=true};
    private readonly Label status=new(){AutoSize=true,MaximumSize=new Size(820,0)};
    private readonly DataGridView grid=new(){Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,
        AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect};
    private readonly System.Windows.Forms.Timer heartbeat=new(){Interval=20};
    private readonly System.Windows.Forms.Timer refresh=new(){Interval=1000};
    private bool busy;

    internal SimulationWindow()
    {
        Text="Simulador de mandos · NextSync";Size=new Size(940,680);MinimumSize=new Size(780,520);StartPosition=FormStartPosition.CenterScreen;
        var root=new TableLayoutPanel(){Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(18)};
        root.RowStyles.Add(new(SizeType.AutoSize));root.RowStyles.Add(new(SizeType.AutoSize));root.RowStyles.Add(new(SizeType.AutoSize));
        root.RowStyles.Add(new(SizeType.Percent,100));root.RowStyles.Add(new(SizeType.AutoSize));
        var title=new Label(){Text="Ocho mandos de prueba para NextSync",AutoSize=true,Font=new Font("Segoe UI",18,FontStyle.Bold)};
        root.Controls.Add(title,0,0);
        root.Controls.Add(new Label(){Text="Simulación local de entradas: no son invitados reales ni mide vídeo/red de Parsec. XInput clásico tiene cuatro ranuras en total.",AutoSize=true,MaximumSize=new Size(850,0),Margin=new Padding(0,8,0,12)},0,1);
        var actions=new FlowLayoutPanel(){AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};
        actions.Controls.AddRange([new Label(){Text="Xbox virtuales:",AutoSize=true,Padding=new Padding(0,6,4,0)},count,create,remove]);root.Controls.Add(actions,0,2);
        grid.Columns.Add("player","Mando simulado");grid.Columns.Add("slot","Ranura XInput");grid.Columns.Add("route","Dónde verlo en NextSync");
        grid.Columns.Add(new DataGridViewButtonColumn(){Name="pulse",HeaderText="Prueba manual",Text="Pulsar A",UseColumnTextForButtonValue=true});
        grid.CellContentClick+=async(_,e)=>
        {
            if(e.RowIndex<0 || e.ColumnIndex!=3 || busy)return;
            int player=e.RowIndex;simulation.SetA(player,true);
            await Task.Delay(180);simulation.SetA(player,false);
        };
        root.Controls.Add(grid,0,3);
        var footer=new FlowLayoutPanel(){AutoSize=true,Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false};
        footer.Controls.Add(status);
        footer.Controls.Add(new Label(){Text="Los mandos empiezan en reposo. Cerrar esta ventana retira solo los simulados. Retirada automática a los 15 minutos.",AutoSize=true,MaximumSize=new Size(850,0)});
        root.Controls.Add(footer,0,4);Controls.Add(root);
        create.Click+=async(_,_)=>await StartAsync();
        remove.Click+=async(_,_)=>{if(busy)return;simulation.Stop();await RefreshAsync();};
        heartbeat.Tick+=(_,_)=>{if(!busy)simulation.Tick();};
        refresh.Tick+=async(_,_)=>{if(!busy)await RefreshAsync();};
        heartbeat.Start();refresh.Start();
        FormClosing+=(_,_)=>{heartbeat.Stop();refresh.Stop();simulation.Stop();};
        FormClosed+=(_,_)=>{simulation.Dispose();heartbeat.Dispose();refresh.Dispose();};
        Shown+=async(_,_)=>await RefreshAsync();
    }

    private async Task StartAsync()
    {
        if(busy)return;busy=true;create.Enabled=remove.Enabled=count.Enabled=false;
        try
        {
            int total=(int)count.Value;
            status.Text="Creando entradas locales…";
            await Task.Run(()=>simulation.Start(total));
        }
        catch(Exception ex){if(!IsDisposed)MessageBox.Show(this,ex.Message,"No se pudieron crear los mandos",MessageBoxButtons.OK,MessageBoxIcon.Error);}
        finally{if(!IsDisposed){busy=false;create.Enabled=remove.Enabled=count.Enabled=true;await RefreshAsync();}}
    }

    private async Task RefreshAsync()
    {
        if(busy || IsDisposed)return;busy=true;
        try
        {
            var snapshot=await Task.Run(simulation.Snapshot);
            if(IsDisposed)return;
            if(grid.RowCount!=snapshot.Created){grid.Rows.Clear();foreach(var p in snapshot.Players)grid.Rows.Add($"Simulado {p.Player}","","",null);}
            for(int i=0;i<snapshot.Players.Length;i++)
            {
                var p=snapshot.Players[i];grid.Rows[i].Cells[1].Value=p.XInputSlot?.ToString() ?? "Sin ranura (lectura xusb)";
                grid.Rows[i].Cells[2].Value=p.XInputSlot.HasValue?$"Mandos de Windows → Xbox {p.XInputSlot}":"Mandos de Windows → Xbox 5-8";
            }
            status.Text=$"Creados: {snapshot.Created} · XInput conectado: {snapshot.XInputConnected}/4 · Simulados con ranura: {snapshot.SimulatedWithXInput} · Preexistentes: {snapshot.ExistingXInput}";
            if(snapshot.Error.Length>0)status.Text+="\n"+snapshot.Error;
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"simulacion-mandos.json"),JsonSerializer.Serialize(snapshot,new JsonSerializerOptions(){WriteIndented=true}));
        }
        catch(Exception ex){if(!IsDisposed)status.Text=ex.Message;}
        finally{busy=false;}
    }
}

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if(args is ["--probe"])
        {
            var before=Enumerable.Range(0,4).Count(slot=>XInput.Poll(slot) is not null);
            SimulationSnapshot during;
            using(var simulation=new Simulation())
            {
                simulation.Start(8);
                Thread.Sleep(1000);during=simulation.Snapshot();
            }
            Thread.Sleep(500);
            int after=Enumerable.Range(0,4).Count(slot=>XInput.Poll(slot) is not null);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"prueba-xinput.json"),JsonSerializer.Serialize(new{Before=before,During=during,After=after},new JsonSerializerOptions(){WriteIndented=true}));
            return;
        }
        ApplicationConfiguration.Initialize();Application.Run(new SimulationWindow());
    }
}
