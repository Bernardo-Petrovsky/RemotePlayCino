namespace RemotePlay;

internal sealed partial class RemotePlayForm
{
    private sealed record ControllerChoice(string Key, string Name, ControllerDevice? Device)
    { public override string ToString() => Name; }
    private readonly CheckBox nintendoLetters = new() { Text = "Usar letras Nintendo", AutoSize = true };
    private readonly Label controllerHint = new() { AutoSize = true };
    private readonly KeyboardPad keyboardPad = new();
    private KeyboardProfiles keyboardProfiles = new();
    private readonly ComboBox keyboardProfile = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private Control? keyboardProfileField;
    private ControllerInput? controllers;
    private string? controllerKey;
    private string controllerName = "Mando guardado";
    private long controllerRevision = -1;
    private int legacyPadSlot;
    private bool updatingControllers;

    private void InitializeControllers(AppSettings? settings)
    {
        keyboardProfiles = new KeyboardProfiles(settings?.ClientKeyboardProfiles, settings?.ClientKeyboardProfile, settings?.ClientKeyboardMap);
        ApplyKeyboardProfiles();
        keyboardProfile.SelectedIndexChanged += (_, _) =>
        {
            if (updatingControllers || keyboardProfile.SelectedIndex == keyboardProfiles.Selected) return;
            keyboardProfiles.Select(keyboardProfile.SelectedIndex);
            keyboardPad.Configure(keyboardProfiles.Active);
            RefreshControllerHint();
        };
        controllerKey = settings?.ClientControllerKey;
        if (controllerKey is null && settings?.ClientPad == 0) controllerKey = "";
        controllerName = GuestSession.CleanName(settings?.ClientControllerName);
        if (controllerName.Length == 0) controllerName = "Mando guardado";
        legacyPadSlot = Math.Clamp((settings?.ClientPad ?? 1) - 1, 0, 3);
        nintendoLetters.Checked = settings?.ClientNintendoLetters ?? false;
        controllers = new ControllerInput();
        controllers.SetNintendoLetters(nintendoLetters.Checked);
        clientPad.SelectedIndexChanged += (_, _) =>
        {
            if (updatingControllers || clientPad.SelectedItem is not ControllerChoice choice) return;
            controllerKey = choice.Key;
            controllerName = choice.Device?.Name ?? choice.Name;
            controllers.Select(choice.Device);
            nintendoLetters.Enabled = choice.Device is { Nintendo: true, JoyCon: null };
            RefreshControllerHint();
        };
        nintendoLetters.CheckedChanged += (_, _) =>
        { controllers.SetNintendoLetters(nintendoLetters.Checked); RefreshControllerHint(); };
        InitializeControllerTest(settings);
        RefreshControllerList();
    }

    private void ApplyKeyboardProfiles()
    {
        keyboardPad.Configure(keyboardProfiles.Active);
        bool previous = updatingControllers;
        updatingControllers = true;
        try
        {
            keyboardProfile.Items.Clear();
            keyboardProfile.Items.AddRange(keyboardProfiles.Items.Select(profile => (object)profile.Name).ToArray());
            keyboardProfile.SelectedIndex = keyboardProfiles.Selected;
        }
        finally { updatingControllers = previous; }
    }

    private void RefreshControllerList()
    {
        if (controllers is null || closing || clientPad.DroppedDown) return;
        ControllerInput.Snapshot current = controllers.Current;
        if (controllerRevision == current.Revision) return;
        controllerRevision = current.Revision;
        if (controllerKey is null && current.Devices.Length != 0)
        {
            ControllerDevice chosen = current.Devices.FirstOrDefault(device => device.Nintendo || device.Name.Contains("DualShock", StringComparison.Ordinal))
                ?? current.Devices.FirstOrDefault(device => device.PlayerIndex == legacyPadSlot) ?? current.Devices[0];
            controllerKey = chosen.Key;
            controllerName = chosen.Name;
        }
        var choices = new List<ControllerChoice> { new("", "Sin mando", null), new(keyboardPad.Key, keyboardPad.Name, keyboardPad) };
        var names = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (ControllerDevice device in current.Devices)
        {
            int index = names.GetValueOrDefault(device.Name) + 1;
            names[device.Name] = index;
            bool duplicate = current.Devices.Count(other => other.Name == device.Name) > 1;
            choices.Add(new(device.Key, duplicate ? $"{device.Name} · {index}" : device.Name, device));
        }
        if (!string.IsNullOrEmpty(controllerKey) && choices.All(choice => choice.Key != controllerKey))
            choices.Add(new(controllerKey, controllerName + " · desconectado", null));
        ControllerChoice selected = choices.FirstOrDefault(choice => choice.Key == controllerKey) ?? choices[0];
        updatingControllers = true;
        clientPad.BeginUpdate();
        try
        {
            clientPad.Items.Clear();
            clientPad.Items.AddRange(choices.ToArray());
            clientPad.SelectedItem = selected;
        }
        finally { clientPad.EndUpdate(); updatingControllers = false; }
        controllers.Select(selected.Device);
        nintendoLetters.Enabled = selected.Device is { Nintendo: true, JoyCon: null };
        RefreshControllerHint();
    }

    private void RefreshControllerHint()
    {
        var pad = (clientPad.SelectedItem as ControllerChoice)?.Device as KeyboardPad;
        video.SetKeyboardPad(pad);
        if (keyboardProfileField is not null) keyboardProfileField.Visible = pad is not null;
        clientInput.Text = pad is null ? "Enviar mi mouse y teclado" : "Enviar mi mouse";
        controllerSettingsButton.Text = pad is null ? "Ajustes del mando…" : "Ajustar botones…";
        controllerSettingsButton.AccessibleName = controllerSettingsButton.Text;
        if (pad is not null) { controllerHint.Text = pad.Guide; return; }
        if (controllers?.Current.Error is { } error) { controllerHint.Text = error; return; }
        if (clientPad.SelectedItem is ControllerChoice { Device: NextSyncIdentity.NamedPad })
        {
            controllerHint.Text = controllers?.Current.Devices.Any(device => device is JoyConPair) == true
                ? "NextSync gestiona los Joy-Con. Selecciona L + R en esta lista para enviar la pareja como un jugador."
                : "NextSync gestiona esta entrada. Para una pareja, conecta ambos lados y activa su salida Xbox en NextSync.";
            return;
        }
        if (clientPad.SelectedItem is ControllerChoice { Device: JoyConPair })
        {
            controllerHint.Text = "Los dos Joy-Con se envían como un mando. Elige un lado en la lista para usarlos por separado.";
            return;
        }
        if (clientPad.SelectedItem is ControllerChoice { Device.JoyCon: not null })
        {
            controllerHint.Text = "En solitario, sujétalo en horizontal. Selecciona L + R para usar los dos juntos.";
            return;
        }
        if (clientPad.SelectedItem is ControllerChoice { Device.Nintendo: true })
            controllerHint.Text = nintendoLetters.Checked
                ? "Letras Nintendo: A/B y X/Y conservan su letra en el mando del juego."
                : "Por posición: B Nintendo → A Xbox; A → B; Y → X; X → Y.";
        else
            controllerHint.Text = "Detección directa por USB o Bluetooth. El anfitrión recibe un mando Xbox virtual.";
    }

    private void RefreshControllerReadout()
    {
        RefreshControllerList();
        RefreshControllerTest();
        // The readout lives on the Client page; while it is hidden or minimized there is nobody to read it.
        if (!padReadout.Visible)
            return;
        if (clientPad.SelectedItem is not ControllerChoice { Device: { } device })
        {
            if (controllerKey == "") padReadout.Text = "Envío del mando desactivado.";
            else if (controllerKey is null) padReadout.Text = "Conecta un mando para detectarlo directamente.";
            else padReadout.Text = "Mando desconectado. La entrada remota queda liberada hasta que vuelva el mismo dispositivo.";
            return;
        }
        if (controllers?.Poll() is not { } pad)
        {
            padReadout.Text = $"{device.Name}\nEsperando datos del mando. Si otra aplicación lo usa en exclusiva, ciérrala.";
            return;
        }
        string buttons = pad.Buttons == 0 ? "—" : ((PadButtons)pad.Buttons).ToString();
        padReadout.Text = $"{device.Name}\nAl juego  {buttons}\nIzq.  {pad.LX}, {pad.LY}\nDer.  {pad.RX}, {pad.RY}\nLT  {pad.LT}    RT  {pad.RT}";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            settingsWindow?.Dispose();
            viewer?.Dispose();
            video.Dispose();
            keyboardPad.Dispose();
            controllers?.Dispose();
        }
        base.Dispose(disposing);
    }
}
