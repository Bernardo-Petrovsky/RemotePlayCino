namespace RemotePlay;

internal sealed partial class RemotePlayForm
{
    internal sealed class KeyboardEditor : Form
    {
        private readonly Dictionary<Keys, Button> buttons = [];
        private readonly Label status = new() { TextAlign = ContentAlignment.MiddleLeft };
        private readonly KeyboardProfiles profiles;
        private readonly ComboBox profileList = new() { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly TextBox profileName = new() { MaxLength = KeyboardProfile.NameLength };
        private readonly NumericUpDown leftStick = Level(), rightStick = Level(), leftTrigger = Level(), rightTrigger = Level();
        private readonly NumericUpDown ramp = new() { Minimum = 0, Maximum = KeyboardProfile.MaxRamp, Increment = 10 };
        private readonly Button tryButton, duplicate, remove;
        private readonly KeyboardPad trial = new();
        private readonly System.Windows.Forms.Timer trialTimer = new() { Interval = 50 };
        private Keys pending;
        private bool trying;
        private bool loading;
        internal KeyboardBindings Map { get; private set; } = new();

        internal KeyboardEditor(KeyboardBindings map) : this(new KeyboardProfiles(oldMap: map.Export())) { }

        internal KeyboardEditor(KeyboardProfiles source)
        {
            profiles = source.Copy();
            Text = "Ajustar botones · Teclado como mando";
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            BackColor = Surface;
            ForeColor = TextColor;
            AutoScroll = true;
            ClientSize = new Size(808, 664);
            KeyPreview = true;

            AddField("Perfil", profileList, 22, 10, 236);
            AddField("Nombre del perfil", profileName, 274, 10, 236);
            duplicate = AddButton("Duplicar", 526, 32, 122);
            remove = AddButton("Eliminar", 664, 32, 122);
            status.SetBounds(22, 74, 764, 46);
            Controls.Add(status);
            int index = 0;
            foreach (var (id, label) in KeyboardBindings.Actions)
            {
                int x = 22 + index / 8 * 264;
                int y = 124 + index % 8 * 43;
                var title = new Label { Text = label, TextAlign = ContentAlignment.MiddleLeft };
                title.SetBounds(x, y, 108, 38);
                Controls.Add(title);
                var button = AddButton("", x + 108, y, 128);
                buttons.Add(id, button);
                button.Click += (_, _) =>
                {
                    StopTrying();
                    pending = id;
                    UpdateLabels($"Pulsa una tecla para {label}. Esc cancela la asignación.");
                };
                index++;
            }
            AddField("Stick izq. (%)", leftStick, 22, 476, 136);
            AddField("Stick der. (%)", rightStick, 179, 476, 136);
            AddField("Gatillo LT (%)", leftTrigger, 336, 476, 136);
            AddField("Gatillo RT (%)", rightTrigger, 493, 476, 136);
            AddField("Suavizado (ms)", ramp, 650, 476, 136);
            var note = new Label
            {
                Text = "El suavizado es el tiempo que tarda el stick en llegar al tope; 0 responde al instante. " +
                    "Después de aplicar, pulsa «Guardar cambios» en la ventana principal para conservar los perfiles.",
                ForeColor = Muted
            };
            note.SetBounds(22, 544, 764, 46);
            Controls.Add(note);
            AddButton("Restaurar originales", 22, 604, 186).Click += (_, _) =>
            {
                StopTrying();
                Fill(new KeyboardProfile { Name = profileName.Text });
                UpdateLabels("Se han restaurado las teclas y la sensibilidad originales. Pulsa Aplicar para usarlas.");
            };
            tryButton = AddButton("Probar teclas", 224, 604, 166);
            tryButton.Click += (_, _) => { if (trying) StopTrying(); else StartTrying(); };
            CancelButton = AddButton("Cancelar", 508, 604, 126);
            CancelButton.DialogResult = DialogResult.Cancel;
            AddButton("Aplicar", 650, 604, 136, true).DialogResult = DialogResult.OK;

            profileList.SelectedIndexChanged += (_, _) => { if (!loading) SwitchTo(() => profiles.Select(profileList.SelectedIndex)); };
            duplicate.Click += (_, _) => SwitchTo(() => profiles.Duplicate(), "Perfil duplicado. Ponle el nombre del juego.");
            remove.Click += (_, _) => { StopTrying(); if (profiles.Remove()) ShowProfile("Perfil eliminado. Cancelar lo recupera."); };
            trialTimer.Tick += (_, _) => ShowTrial();
            Deactivate += (_, _) => StopTrying();
            ShowProfile();
        }

        private static NumericUpDown Level() => new() { Minimum = KeyboardProfile.MinLevel, Maximum = 100, Increment = 5 };

        private void AddField(string caption, Control input, int x, int y, int width)
        {
            var title = new Label { Text = caption, ForeColor = Muted };
            title.SetBounds(x, y, width, 21);
            StyleInput(input, caption);
            input.Dock = DockStyle.None;
            input.SetBounds(x, y + 23, width, input.Height);
            Controls.Add(title);
            Controls.Add(input);
        }

        private Button AddButton(string caption, int x, int y, int width, bool primary = false)
        {
            var button = new Button { Text = caption, Location = new Point(x,y), Width = width };
            StyleButton(button, primary);
            Controls.Add(button);
            return button;
        }

        private KeyboardProfile Draft() => new()
        {
            Name = profileName.Text, Map = Map.Export(), LeftStick = (int)leftStick.Value, RightStick = (int)rightStick.Value,
            LeftTrigger = (int)leftTrigger.Value, RightTrigger = (int)rightTrigger.Value, RampMs = (int)ramp.Value
        };

        internal KeyboardProfiles Result()
        {
            profiles.Update(Draft());
            return profiles.Copy();
        }

        private void SwitchTo(Action change, string? message = null)
        {
            StopTrying();
            profiles.Update(Draft());
            change();
            ShowProfile(message);
        }

        private void Fill(KeyboardProfile profile)
        {
            Map = new(profile.Map);
            pending = Keys.None;
            profileName.Text = profile.Name;
            leftStick.Value = profile.LeftStick;
            rightStick.Value = profile.RightStick;
            leftTrigger.Value = profile.LeftTrigger;
            rightTrigger.Value = profile.RightTrigger;
            ramp.Value = profile.RampMs;
        }

        private void ShowProfile(string? message = null)
        {
            loading = true;
            profileList.Items.Clear();
            profileList.Items.AddRange(profiles.Items.Select(item => (object)item.Name).ToArray());
            profileList.SelectedIndex = profiles.Selected;
            loading = false;
            Fill(profiles.Active);
            duplicate.Enabled = profiles.Items.Count < KeyboardProfiles.Limit;
            remove.Enabled = profiles.Items.Count > 1;
            if (message is null) UpdateLabels(); else UpdateLabels(message);
        }

        private void UpdateLabels(string message = "Elige un botón y pulsa una tecla. Si ya está en uso, las dos acciones intercambiarán sus teclas.")
        {
            status.Text = message;
            foreach (var (id, label) in KeyboardBindings.Actions)
            {
                var button = buttons[id];
                StyleButton(button, id == pending);
                button.Text = id == pending ? "Pulsa tecla…" : KeyboardBindings.Name(Map[id]);
                button.AccessibleName = $"{label} · {button.Text}";
            }
        }

        // The trial uses its own pad: nothing pressed here reaches the session.
        internal void StartTrying()
        {
            trying = true;
            pending = Keys.None;
            trial.Configure(Draft());
            UpdateLabels();
            tryButton.Text = "Terminar prueba";
            trialTimer.Start();
            ShowTrial();
        }

        internal void StopTrying()
        {
            if (!trying) return;
            trying = false;
            trialTimer.Stop();
            trial.Reset();
            tryButton.Text = "Probar teclas";
            UpdateLabels();
        }

        internal bool TryKey(Keys key, bool pressed)
        {
            if (!trying || !trial.Set(key, pressed)) return false;
            StyleButton(buttons[Map.Resolve(key)], pressed);
            ShowTrial();
            return true;
        }

        private void ShowTrial()
        {
            if (!trying || trial.Poll() is not { } pad) return;
            static string Percent(int value, int full) => $"{Math.Round(value * 100.0 / full)} %";
            status.Text = "Pulsa tus teclas: se iluminan aquí y no llegan al juego. Esc termina la prueba.\n" +
                $"Izq. {Percent(pad.LX, short.MaxValue)}, {Percent(pad.LY, short.MaxValue)}   ·   " +
                $"Der. {Percent(pad.RX, short.MaxValue)}, {Percent(pad.RY, short.MaxValue)}   ·   " +
                $"LT {Percent(pad.LT, byte.MaxValue)}   ·   RT {Percent(pad.RT, byte.MaxValue)}";
        }

        internal bool CaptureKey(Keys key)
        {
            if (pending == Keys.None) return false;
            if (key == Keys.Escape)
            {
                pending = Keys.None;
                UpdateLabels();
                return true;
            }
            var other = Map.Resolve(key);
            var id = pending;
            if (!Map.Assign(id, key))
            {
                status.Text = "Tecla no disponible. Usa una letra, número, flecha o Espacio. Esc cancela.";
                return true;
            }
            pending = Keys.None;
            if (other != Keys.None && other != id)
            {
                static string LabelFor(Keys action) => KeyboardBindings.Actions.First(a => a.Id == action).Label;
                UpdateLabels($"Intercambio realizado entre {LabelFor(id)} y {LabelFor(other)}.");
            }
            else UpdateLabels();
            return true;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Alt | Keys.F4)) return base.ProcessCmdKey(ref msg, keyData);
            if (trying && keyData == Keys.Escape)
            {
                StopTrying();
                return true;
            }
            return CaptureKey(keyData) || TryKey(keyData, true) || base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (CaptureKey(e.KeyData)) e.SuppressKeyPress = true;
            else base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (TryKey(e.KeyCode, false)) e.Handled = true;
            else base.OnKeyUp(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                trialTimer.Dispose();
                trial.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
