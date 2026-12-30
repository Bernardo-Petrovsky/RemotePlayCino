using System.Diagnostics;

namespace RemotePlay;

internal sealed partial class RemotePlayForm
{
    private readonly TrackBar deadLeft = NewSlider(DeadZone.MaxPercent, 0);
    private readonly TrackBar deadRight = NewSlider(DeadZone.MaxPercent, 0);
    private readonly TrackBar deadTriggers = NewSlider(DeadZone.MaxPercent, 0);
    private readonly TrackBar rumbleStrong = NewSlider(100, 60);
    private readonly TrackBar rumbleWeak = NewSlider(100, 60);
    private readonly Button rumbleTest = new() { Text = "Probar vibración", Width = 170 };
    private readonly Button calibrateGyro = new() { Text = "Recalibrar giroscopio", Width = 190 };
    private readonly Label testHint = new() { AutoSize = true };
    private readonly ControllerTestView testView = new();
    private readonly Button verifyJoyCon = new() { Text = "Comprobar sensores Joy-Con", AutoSize = true };
    private readonly Label joyConCheckStatus = new() { AutoSize = true };
    private JoyConSensorCheck? joyConCheck;
    private ControllerDevice? checkDevice;
    private long checkStarted;
    private bool rumbling;

    private static TrackBar NewSlider(int maximum, int value) => new()
    {
        Minimum = 0, Maximum = maximum, Value = value, TickStyle = TickStyle.None, AutoSize = false,
        Height = 30, SmallChange = 1, LargeChange = 5
    };

    private readonly Button controllerSettingsButton = new() { Text = "Ajustes del mando…", Width = 190, AccessibleName = "Abrir los ajustes del mando" };
    private readonly Button refreshDevices = new() { Text = "Actualizar lista", Width = 150 };
    private readonly Label detectedDevices = new() { AutoSize = true };
    private ControllerSettingsWindow? settingsWindow;

    private Control BuildControllerSettings()
    {
        var content = Stack(Surface, Padding.Empty);
        content.Dock = DockStyle.Top;
        content.Controls.Add(Heading("Ajustes del mando"));
        content.Controls.Add(StatusLine(padReadout, content, TextColor));
        content.Controls.Add(ClientDivider());
        content.Controls.Add(Subheading("Probar mando"));
        content.Controls.Add(testView);
        testHint.Text = "Mueve el mando para ver el giroscopio. Mantenlo quieto sobre una mesa y pulsa Recalibrar si las barras no quedan en el centro.";
        content.Controls.Add(StatusLine(testHint, content, Muted));
        StyleButton(verifyJoyCon);
        content.Controls.Add(verifyJoyCon);
        content.Controls.Add(StatusLine(joyConCheckStatus, content, TextColor));
        content.Controls.Add(Subheading("Zona muerta"));
        content.Controls.Add(Field("Stick izquierdo (%)", deadLeft));
        content.Controls.Add(Field("Stick derecho (%)", deadRight));
        content.Controls.Add(Field("Gatillos (%)", deadTriggers));
        content.Controls.Add(Subheading("Vibración"));
        content.Controls.Add(Field("Motor fuerte (%)", rumbleStrong));
        content.Controls.Add(Field("Motor suave (%)", rumbleWeak));
        StyleButton(rumbleTest);
        StyleButton(calibrateGyro);
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        actions.Controls.AddRange(rumbleTest, calibrateGyro);
        content.Controls.Add(actions);
        content.Controls.Add(StatusLine(new Label
        {
            AutoSize = true,
            Text = "La zona muerta se aplica antes de enviar el mando. Si el mando no vibra, no admite vibración por esta conexión. La sensibilidad del giroscopio dentro del juego se ajusta en NextSync. Los cambios se conservan con «Guardar cambios»."
        }, content, Muted));
        content.Controls.Add(ClientDivider());
        content.Controls.Add(Subheading("Dispositivos detectados"));
        content.Controls.Add(StatusLine(detectedDevices, content, TextColor));
        StyleButton(refreshDevices);
        refreshDevices.Margin = new Padding(0, 10, 0, 0);
        content.Controls.Add(refreshDevices);
        return content;
    }

    private void OpenControllerSettings()
    {
        settingsWindow ??= new ControllerSettingsWindow(this, BuildControllerSettings());
        RefreshDetectedDevices();
        if (!settingsWindow.Visible) settingsWindow.Show(this);
        RefreshControllerTest();
        settingsWindow.Activate();
    }

    private void RefreshDetectedDevices()
    {
        string[] lines = controllers?.DescribeDevices() ?? [];
        detectedDevices.Text = lines.Length == 0 ? "No se detecta ningún dispositivo." : string.Join(Environment.NewLine, lines);
    }

    // Separate window so the main window stays short; closing it only hides it, so its controls keep their state.
    private sealed class ControllerSettingsWindow : Form
    {
        internal ControllerSettingsWindow(Form owner, Control content)
        {
            Text = "Ajustes del mando";
            Icon = owner.Icon;
            Font = owner.Font;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            ClientSize = new Size(660, 780);
            MinimumSize = new Size(520, 420);
            BackColor = Surface;
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Surface, Padding = new Padding(24) };
            scroll.Controls.Add(content);
            Controls.Add(scroll);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
            }
            base.OnFormClosing(e);
        }
    }

    private void InitializeControllerTest(AppSettings? settings)
    {
        deadLeft.Value = Math.Clamp(settings?.ClientDeadZoneLeft ?? 0, 0, DeadZone.MaxPercent);
        deadRight.Value = Math.Clamp(settings?.ClientDeadZoneRight ?? 0, 0, DeadZone.MaxPercent);
        deadTriggers.Value = Math.Clamp(settings?.ClientDeadZoneTriggers ?? 0, 0, DeadZone.MaxPercent);
        ApplyDeadZone();
        deadLeft.ValueChanged += (_, _) => ApplyDeadZone();
        deadRight.ValueChanged += (_, _) => ApplyDeadZone();
        deadTriggers.ValueChanged += (_, _) => ApplyDeadZone();
        controllerSettingsButton.Click += (_, _) =>
        {
            if (clientPad.SelectedItem is not ControllerChoice { Device: KeyboardPad })
            {
                OpenControllerSettings();
                return;
            }
            keyboardPad.Reset();
            using var editor = new KeyboardEditor(keyboardProfiles);
            if (editor.ShowDialog(this) != DialogResult.OK) return;
            keyboardProfiles = editor.Result();
            ApplyKeyboardProfiles();
            RefreshControllerHint();
            settingsFeedback.Text = "Pulsa Guardar cambios para conservar los perfiles de teclado.";
        };
        refreshDevices.Click += (_, _) => RefreshDetectedDevices();
        rumbleTest.Click += async (_, _) => await RunRumbleTestAsync();
        calibrateGyro.Click += async (_, _) => await CalibrateGyroAsync();
        verifyJoyCon.Click += (_, _) =>
        {
            if (joyConCheck is not null)
            {
                FinishJoyConCheck("Comprobación cancelada.");
                return;
            }
            if (clientPad.SelectedItem is not ControllerChoice { Device.Identity.Kind: PadKind.JoyCon, Device: { } device })
                return;
            checkDevice = device;
            joyConCheck = new JoyConSensorCheck();
            checkStarted = Stopwatch.GetTimestamp();
            verifyJoyCon.Text = "Cancelar comprobación";
            RefreshControllerTest();
        };
    }

    private void ApplyDeadZone() =>
        controllers?.SetDeadZone(new DeadZone(deadLeft.Value, deadRight.Value, deadTriggers.Value));

    private async Task RunRumbleTestAsync()
    {
        if (rumbling || controllers is null) return;
        rumbling = true;
        rumbleTest.Enabled = false;
        try
        {
            controllers.Rumble((byte)(rumbleStrong.Value * 255 / 100), (byte)(rumbleWeak.Value * 255 / 100));
            await Task.Delay(700);
        }
        finally
        {
            controllers.Rumble(0, 0);
            rumbling = false;
            rumbleTest.Enabled = true;
        }
    }

    private async Task CalibrateGyroAsync()
    {
        if (controllers is null) return;
        calibrateGyro.Enabled = false;
        try
        {
            controllers.SetMotionBias(null);
            var samples = new List<MotionSample>();
            for (int i = 0; i < 25 && !closing; i++)
            {
                if (controllers.PollMotionRaw() is { } sample) samples.Add(sample);
                await Task.Delay(10);
            }
            if (samples.Count > 0) controllers.SetMotionBias(MotionSample.Average(samples));
            testHint.Text = samples.Count > 0
                ? "Giroscopio recalibrado con el mando quieto."
                : "No llegan datos de giroscopio de este mando.";
        }
        finally { calibrateGyro.Enabled = true; }
    }

    private void RefreshControllerTest()
    {
        if (!testView.Visible || controllers is null)
        {
            if (joyConCheck is not null) FinishJoyConCheck("");
            return;
        }
        var device = (clientPad.SelectedItem as ControllerChoice)?.Device;
        verifyJoyCon.Enabled = device?.Identity is { Kind: PadKind.JoyCon };
        if (device != checkDevice)
        {
            checkDevice = device;
            FinishJoyConCheck("");
        }
        if (device is null)
        {
            testView.Show(null, null, deadLeft.Value, deadRight.Value, "Selecciona un mando para probarlo.");
            return;
        }
        MotionSample? motion = controllers.PollMotion();
        testView.Show(controllers.Poll(), motion, deadLeft.Value, deadRight.Value,
            motion is null ? "Sin giroscopio: este mando no lo trae, o todavía no responde." : "");
        if (joyConCheck is not { } check) return;
        check.Observe(motion, Stopwatch.GetElapsedTime(checkStarted));
        if (check.Complete)
        {
            FinishJoyConCheck("Giroscopio detectado y las seis orientaciones del acelerómetro confirmadas en este PC.");
            return;
        }
        string guide = motion is null
            ? "Esperando lecturas del Joy-Con seleccionado."
            : $"Apoya el Joy-Con sobre cada cara y canto. Si usas L + R, mueve ambos juntos.\n" +
              $"Acelerómetro · {(check.Remaining.Length == 0 ? "6 orientaciones" : $"faltan {check.Remaining}")}. " +
              $"Giroscopio · {(check.HasMotion ? "detectado" : "gira el mando")}.";
        if (joyConCheckStatus.Text != guide) joyConCheckStatus.Text = guide;
    }

    private void FinishJoyConCheck(string message)
    {
        joyConCheck = null;
        verifyJoyCon.Text = "Comprobar sensores Joy-Con";
        joyConCheckStatus.Text = message;
    }

    // Live view of sticks (with their dead zone) and of the gyroscope and accelerometer axes.
    private sealed class ControllerTestView : Control
    {
        private PadState? pad;
        private MotionSample? motion;
        private int leftZone, rightZone;
        private string message = "";

        internal ControllerTestView()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            Height = 250;
            Dock = DockStyle.Top;
            Margin = new Padding(0, 0, 0, 11);
            AccessibleName = "Prueba en vivo del mando";
        }

        internal void Show(PadState? newPad, MotionSample? newMotion, int left, int right, string newMessage)
        {
            if (pad == newPad && motion == newMotion && leftZone == left && rightZone == right && message == newMessage) return;
            (pad, motion, leftZone, rightZone, message) = (newPad, newMotion, left, right, newMessage);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Surface);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            const int diameter = 104;
            DrawStick(g, new Rectangle(0, 8, diameter, diameter), pad?.LX, pad?.LY, leftZone, "Stick izq.");
            DrawStick(g, new Rectangle(diameter + 16, 8, diameter, diameter), pad?.RX, pad?.RY, rightZone, "Stick der.");
            int left = 2 * diameter + 40;
            if (message.Length != 0 && motion is null)
            {
                TextRenderer.DrawText(g, message, Font, new Rectangle(left, 8, Math.Max(10, Width - left), 90), Muted,
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }
            if (motion is not { } m) return;
            string[] names = ["Giro X", "Giro Y", "Giro Z", "Acel. X", "Acel. Y", "Acel. Z"];
            short[] raw = [m.Gx, m.Gy, m.Gz, m.Ax, m.Ay, m.Az];
            for (int i = 0; i < 6; i++)
            {
                bool gyro = i < 3;
                double range = gyro ? 8000 : 16384; // 500 °/s and 2 g at full travel of the bar
                string text = gyro ? $"{raw[i] / 16.0:0} °/s" : $"{raw[i] / 8192.0:0.00} g";
                DrawBar(g, left, 10 + i * 36, names[i], raw[i], range, text);
            }
        }

        private void DrawBar(Graphics g, int left, int top, string name, short value, double range, string text)
        {
            TextRenderer.DrawText(g, name, Font, new Point(left, top), TextColor, TextFormatFlags.NoPrefix);
            int trackLeft = left + 62, trackWidth = Math.Max(40, Width - trackLeft - 78), trackTop = top + 3;
            using var track = new SolidBrush(Input);
            using var fill = new SolidBrush(Accent);
            using var mid = new Pen(Muted);
            g.FillRectangle(track, trackLeft, trackTop, trackWidth, 12);
            int center = trackLeft + trackWidth / 2;
            double fraction = Math.Clamp(value / range, -1, 1);
            int length = (int)Math.Round(fraction * trackWidth / 2);
            g.FillRectangle(fill, Math.Min(center, center + length), trackTop, Math.Abs(length), 12);
            g.DrawLine(mid, center, trackTop - 2, center, trackTop + 14);
            TextRenderer.DrawText(g, text, Font, new Point(trackLeft + trackWidth + 8, top), Muted, TextFormatFlags.NoPrefix);
        }

        private void DrawStick(Graphics g, Rectangle box, short? x, short? y, int zonePercent, string caption)
        {
            using var outline = new Pen(Muted);
            using var zone = new Pen(Accent) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            using var dot = new SolidBrush(Accent);
            g.DrawEllipse(outline, box);
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f, radius = box.Width / 2f;
            g.DrawLine(outline, cx - radius, cy, cx + radius, cy);
            g.DrawLine(outline, cx, cy - radius, cx, cy + radius);
            float zoneRadius = radius * zonePercent / 100f;
            if (zoneRadius >= 1) g.DrawEllipse(zone, cx - zoneRadius, cy - zoneRadius, zoneRadius * 2, zoneRadius * 2);
            if (x is { } px && y is { } py)
            {
                float dx = Math.Clamp(px / 32767f, -1f, 1f) * (radius - 5), dy = -Math.Clamp(py / 32767f, -1f, 1f) * (radius - 5);
                g.FillEllipse(dot, cx + dx - 5, cy + dy - 5, 10, 10);
            }
            TextRenderer.DrawText(g, zonePercent > 0 ? $"{caption} · {zonePercent} %" : caption, Font,
                new Point(box.X, box.Bottom + 6), TextColor, TextFormatFlags.NoPrefix);
        }
    }
}
