namespace RemotePlay;

internal sealed partial class RemotePlayForm
{
    internal sealed class KeyboardEditor : Form
    {
        private readonly Dictionary<Keys, Button> buttons = [];
        private readonly Label status = new() { TextAlign = ContentAlignment.MiddleLeft };
        private Keys pending;
        internal KeyboardBindings Map { get; private set; }

        internal KeyboardEditor(KeyboardBindings map)
        {
            Map = new(map.Export());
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
            ClientSize = new Size(808, 516);
            KeyPreview = true;

            status.SetBounds(22, 8, 764, 46);
            Controls.Add(status);
            int index = 0;
            foreach (var (id, label) in KeyboardBindings.Actions)
            {
                int x = 22 + index / 8 * 264;
                int y = 58 + index % 8 * 43;
                var title = new Label { Text = label, TextAlign = ContentAlignment.MiddleLeft };
                title.SetBounds(x, y, 108, 38);
                Controls.Add(title);
                var button = AddButton("", x + 108, y, 128);
                buttons.Add(id, button);
                button.Click += (_, _) =>
                {
                    pending = id;
                    UpdateLabels($"Pulsa una tecla para {label}. Esc cancela la asignación.");
                };
                index++;
            }
            var note = new Label { Text = "Después de aplicar, pulsa «Guardar cambios» en la ventana principal para conservar el ajuste.", ForeColor = Muted };
            note.SetBounds(22, 412, 764, 30);
            Controls.Add(note);
            AddButton("Restaurar originales", 22, 456, 196).Click += (_, _) =>
            {
                Map = new();
                pending = Keys.None;
                UpdateLabels("Se han restaurado las teclas originales. Pulsa Aplicar para usarlas.");
            };
            CancelButton = AddButton("Cancelar", 508, 456, 126);
            CancelButton.DialogResult = DialogResult.Cancel;
            AddButton("Aplicar", 650, 456, 136, true).DialogResult = DialogResult.OK;
            UpdateLabels();
        }

        private Button AddButton(string caption, int x, int y, int width, bool primary = false)
        {
            var button = new Button { Text = caption, Location = new Point(x,y), Width = width };
            StyleButton(button, primary);
            Controls.Add(button);
            return button;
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

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
            (keyData != (Keys.Alt | Keys.F4) && CaptureKey(keyData)) || base.ProcessCmdKey(ref msg, keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (CaptureKey(e.KeyData)) e.SuppressKeyPress = true;
            else base.OnKeyDown(e);
        }
    }
}
