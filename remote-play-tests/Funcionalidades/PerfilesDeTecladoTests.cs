using Xunit;

namespace RemotePlay.Tests.Funcionalidades;

public sealed class PerfilesDeTecladoTests
{
    [Fact]
    public void Un_perfil_antiguo_conserva_sus_teclas_y_la_respuesta_inmediata()
    {
        var mapa = new KeyboardBindings();
        mapa.Assign(Keys.J, Keys.Space);
        var perfiles = new KeyboardProfiles(oldMap: mapa.Export());

        KeyboardProfile unico = Assert.Single(perfiles.Items);
        Assert.Equal(Keys.Space, new KeyboardBindings(unico.Map)[Keys.J]);
        Assert.Equal((100, 100, 100, 100, 0), (unico.LeftStick, unico.RightStick, unico.LeftTrigger, unico.RightTrigger, unico.RampMs));
    }

    [Fact]
    public void Los_perfiles_y_el_elegido_se_guardan_y_se_recuperan()
    {
        using var carpeta = new CarpetaTemporal();
        var perfiles = new KeyboardProfiles();
        Assert.True(perfiles.Duplicate());
        perfiles.Update(perfiles.Active with { Name = "Carreras", LeftStick = 60, RampMs = 120 });
        string ruta = carpeta.Archivo("settings.json");
        new AppSettings { ClientKeyboardProfiles = [.. perfiles.Items], ClientKeyboardProfile = perfiles.Active.Name }.Save(ruta);

        AppSettings leido = AppSettings.Load(ruta)!;
        var vuelto = new KeyboardProfiles(leido.ClientKeyboardProfiles, leido.ClientKeyboardProfile);

        Assert.Equal(["General", "Carreras"], vuelto.Items.Select(perfil => perfil.Name));
        Assert.Equal(("Carreras", 60, 120), (vuelto.Active.Name, vuelto.Active.LeftStick, vuelto.Active.RampMs));
    }

    [Fact]
    public void Los_datos_invalidos_se_corrigen_y_los_nombres_no_se_repiten()
    {
        var perfiles = new KeyboardProfiles([null, new() { Name = "A", LeftStick = 900, RampMs = -5 }, new() { Name = " a " }, new() { Name = "\n" }], "no existe");
        Assert.Equal(["A", "a 2", "General"], perfiles.Items.Select(perfil => perfil.Name));
        Assert.Equal((100, 0, 0), (perfiles.Active.LeftStick, perfiles.Active.RampMs, perfiles.Selected));
        while (perfiles.Duplicate()) { /* Hasta el límite. */ }
        Assert.Equal(KeyboardProfiles.Limit, perfiles.Items.Count);
        while (perfiles.Remove()) { /* Siempre queda uno. */ }
        Assert.Single(perfiles.Items);
    }

    [Fact]
    public void Cada_stick_y_gatillo_tiene_su_nivel()
    {
        using var mando = new KeyboardPad();
        mando.Configure(new KeyboardProfile { LeftStick = 50, RightStick = 80, LeftTrigger = 40, RightTrigger = 20 });
        foreach (Keys tecla in new[] { Keys.W, Keys.Left, Keys.Z, Keys.C }) mando.Set(tecla, true);
        PadState estado = mando.Poll()!.Value;
        Assert.InRange(estado.LY, (short)16383, (short)16384);
        Assert.InRange(estado.RX, (short)-26214, (short)-26213);
        Assert.Equal((102, 51), (estado.LT, estado.RT));
    }

    [Fact]
    public void El_suavizado_sube_poco_a_poco_y_soltar_vuelve_al_centro()
    {
        long reloj = 5000;
        using var mando = new KeyboardPad(() => reloj);
        mando.Configure(new KeyboardProfile { RampMs = 100 });
        mando.Set(Keys.D, true);
        Assert.Equal(0, mando.Poll()!.Value.LX);
        reloj += 50;
        Assert.InRange(mando.Poll()!.Value.LX, (short)16383, (short)16384);
        reloj += 60;
        Assert.Equal(short.MaxValue, mando.Poll()!.Value.LX);
        mando.Set(Keys.D, false);
        reloj += 25;
        Assert.InRange(mando.Poll()!.Value.LX, (short)24575, (short)24576);
        reloj += 100;
        Assert.Equal(default(PadState), mando.Poll());
    }

    [Fact]
    public void Cambiar_de_perfil_o_perder_el_foco_deja_el_mando_neutro_a_mitad_del_recorrido()
    {
        long reloj = 0;
        using var mando = new KeyboardPad(() => reloj);
        mando.Configure(new KeyboardProfile { RampMs = 100 });
        mando.Set(Keys.D, true);
        reloj += 50;
        mando.Reset();
        Assert.Equal(default(PadState), mando.Poll());
        mando.Set(Keys.D, true);
        reloj += 50;
        mando.Configure(new KeyboardProfile { Name = "Otro" });
        reloj += 50;
        Assert.Equal(default(PadState), mando.Poll());
    }

    [Fact]
    public void El_editor_prueba_las_teclas_y_no_toca_los_perfiles_hasta_aplicar()
    {
        var originales = new KeyboardProfiles();
        using var editor = new RemotePlayForm.KeyboardEditor(originales);
        editor.StartPosition = FormStartPosition.Manual;
        editor.Location = new Point(-20000, -20000);
        editor.Show();
        Assert.False(editor.TryKey(Keys.J, true));
        editor.StartTrying();
        Button botonA = editor.Controls.OfType<Button>().Single(boton => boton.Text == "J");
        Color normal = botonA.BackColor;
        Assert.True(editor.TryKey(Keys.J, true));
        Assert.NotEqual(normal, botonA.BackColor);
        Assert.True(editor.TryKey(Keys.J, false));
        Assert.Equal(normal, botonA.BackColor);
        editor.StopTrying();
        Assert.False(editor.TryKey(Keys.J, true));

        editor.Controls.OfType<Button>().Single(boton => boton.Text == "Duplicar").PerformClick();
        editor.Controls.OfType<TextBox>().Single().Text = "Carreras";
        KeyboardProfiles resultado = editor.Result();
        Assert.Equal(["General", "Carreras"], resultado.Items.Select(perfil => perfil.Name));
        Assert.Equal("Carreras", resultado.Active.Name);
        Assert.Single(originales.Items);
    }
}
