using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class TecladoComoMandoTests
{
    [Fact]
    public void Visor_separa_escritura_y_suelta_al_perder_foco_desconectar_o_cambiar_mando()
    {
        using var pad = new KeyboardPad();
        using var viewer = new RemotePlayForm.VideoSurface();
        var packets = new List<byte[]>();
        viewer.InputSink = packets.Add;
        viewer.DesktopDevices = GuestDevices.Desktop;
        viewer.SetKeyboardPad(pad);
        Assert.Equal(InputFeed.Packet(InputFeed.ReleaseAll), Assert.Single(packets));
        Assert.Equal(GuestDevices.Mouse, viewer.DesktopDevices);
        viewer.DesktopDevices = GuestDevices.Keyboard;
        Assert.False(viewer.CaptureInput);
        viewer.SetFrame(new VideoFrame(new Bitmap(2, 2)));
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var type = viewer.GetType();
        type.GetMethod("OnKeyDown", flags)!.Invoke(viewer, [new KeyEventArgs(Keys.J)]);
        Assert.Equal(default(PadState), pad.Poll());
        pad.Set(Keys.J, true);
        viewer.SetKeyboardPad(pad);
        Assert.Equal((ushort)PadButtons.A, pad.Poll()!.Value.Buttons);
        type.GetMethod("OnLostFocus", flags)!.Invoke(viewer, [EventArgs.Empty]);
        Assert.Equal(default(PadState), pad.Poll());
        pad.Set(Keys.W, true);
        viewer.SetFrame(null);
        Assert.Equal(default(PadState), pad.Poll());
        pad.Set(Keys.C, true);
        viewer.SetKeyboardPad(null);
        Assert.Equal(default(PadState), pad.Poll());
        Assert.Equal(GuestDevices.Keyboard, viewer.DesktopDevices);
        Assert.Single(packets);
    }

    [Fact]
    public void Reasignar_intercambia_teclas_y_cancela_pulsaciones_previas()
    {
        using var pad = new KeyboardPad();
        pad.Set(Keys.J, true);
        var map = pad.Bindings;
        Assert.True(map.Assign(Keys.J, Keys.W));
        Assert.True(map.Assign(Keys.C, Keys.Space));
        Assert.False(pad.Maps(Keys.Space));
        pad.Configure(map);
        Assert.Equal(default(PadState), pad.Poll());
        Assert.False(pad.Set(Keys.C, true));
        pad.Set(Keys.W, true);
        pad.Set(Keys.J, true);
        pad.Set(Keys.Space, true);
        var state = pad.Poll()!.Value;
        Assert.Equal((ushort)PadButtons.A, state.Buttons);
        Assert.Equal(32767, state.LY);
        Assert.Equal(255, state.RT);
    }

    [Fact]
    public void Perfil_conserva_asignaciones_y_rechaza_duplicados_y_atajos()
    {
        var map = new KeyboardBindings();
        foreach (var key in new[] { Keys.F11, Keys.Escape, Keys.Tab, Keys.Control | Keys.S, Keys.None })
            Assert.False(map.Assign(Keys.J, key));
        Assert.True(map.Assign(Keys.J, Keys.Space));
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            new AppSettings { ClientKeyboardMap = map.Export() }.Save(path);
            var saved = AppSettings.Load(path)!.ClientKeyboardMap!;
            Assert.Equal(Keys.Space, new KeyboardBindings(saved)[Keys.J]);
            saved[(int)Keys.J] = (int)Keys.K;
            Assert.Equal(Keys.J, new KeyboardBindings(saved)[Keys.J]);
            Assert.Equal(Keys.J, new KeyboardBindings(null)[Keys.J]);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Editor_aisla_borrador_cancela_y_restaura()
    {
        var original = new KeyboardBindings();
        using var editor = new RemotePlayForm.KeyboardEditor(original);
        editor.StartPosition = FormStartPosition.Manual;
        editor.Location = new Point(-20000, -20000);
        editor.Show();
        var buttons = editor.Controls.OfType<Button>().ToArray();
        var action = buttons.Single(b => b.Text == "J");
        action.PerformClick();
        Assert.True(editor.CaptureKey(Keys.F11));
        Assert.True(editor.CaptureKey(Keys.Escape));
        Assert.False(editor.CaptureKey(Keys.Space));
        Assert.Equal("J", action.Text);
        action.PerformClick();
        Assert.True(editor.CaptureKey(Keys.Space));
        Assert.Equal(Keys.Space, editor.Map[Keys.J]);
        Assert.Equal(Keys.J, original[Keys.J]);
        buttons.Single(b => b.Text == "Restaurar originales").PerformClick();
        Assert.Equal(Keys.J, editor.Map[Keys.J]);
    }

    [Theory]
    [InlineData(Keys.J, PadButtons.A)]
    [InlineData(Keys.K, PadButtons.B)]
    [InlineData(Keys.U, PadButtons.X)]
    [InlineData(Keys.I, PadButtons.Y)]
    [InlineData(Keys.Q, PadButtons.LB)]
    [InlineData(Keys.E, PadButtons.RB)]
    [InlineData(Keys.V, PadButtons.LS)]
    [InlineData(Keys.B, PadButtons.RS)]
    [InlineData(Keys.Enter, PadButtons.Start)]
    [InlineData(Keys.Back, PadButtons.Back)]
    [InlineData(Keys.T, PadButtons.Up)]
    [InlineData(Keys.F, PadButtons.Left)]
    [InlineData(Keys.G, PadButtons.Down)]
    [InlineData(Keys.H, PadButtons.Right)]
    public void Botones_sin_repeticiones(Keys key, object button)
    {
        using var pad = new KeyboardPad();
        Assert.True(pad.Set(key, true));
        pad.Set(key, true);
        Assert.Equal((ushort)(PadButtons)button, pad.Poll()!.Value.Buttons);
        pad.Set(key, false);
        Assert.Equal(default(PadState), pad.Poll());
    }

    [Fact]
    public void Se_combinan_sticks_gatillos_y_botones_en_el_protocolo_existente()
    {
        using var pad = new KeyboardPad();
        foreach (var key in new[] { Keys.W, Keys.D, Keys.Left, Keys.Z, Keys.C, Keys.J })
            pad.Set(key, true);
        var bytes = new byte[PadState.PacketSize];
        PadState.Write(bytes, pad.Poll());
        var s = PadState.Read(bytes)!.Value;
        Assert.InRange(s.LX, (short)23169, (short)23171);
        Assert.Equal(s.LX, s.LY);
        Assert.Equal(-32767, s.RX);
        Assert.Equal(255, s.LT);
        Assert.Equal(255, s.RT);
        Assert.Equal((ushort)PadButtons.A, s.Buttons);
        pad.Reset();
        Assert.Equal(default(PadState), pad.Poll());
    }

    [Fact]
    public void Opuestos_se_anulan_y_vuelve_la_tecla_aun_pulsada()
    {
        using var pad = new KeyboardPad();
        Assert.False(pad.Set(Keys.F11, true));
        Assert.False(pad.Set(Keys.Escape, true));
        foreach (var key in new[] { Keys.A, Keys.D, Keys.T, Keys.G, Keys.Up, Keys.Down })
            pad.Set(key, true);
        Assert.Equal(default(PadState), pad.Poll());
        pad.Set(Keys.D, false);
        Assert.Equal(-32767, pad.Poll()!.Value.LX);
    }
}
