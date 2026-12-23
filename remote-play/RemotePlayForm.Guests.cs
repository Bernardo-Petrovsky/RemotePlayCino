using System.Drawing.Drawing2D;
using System.Diagnostics;

namespace RemotePlay;

internal sealed partial class RemotePlayForm
{
    private sealed record GuestCard(Control Root, Label Duration, Label Performance, Label Profile)
    {
        internal VideoQuality? LastProfile { get; set; }
    }
    private readonly Dictionary<GuestSession, GuestCard> guestCards = [];
    private readonly FlowLayoutPanel guestList = new()
    {
        Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
        WrapContents = false, Margin = Padding.Empty
    };
    private readonly Label guestCount = new() { AutoSize = true, ForeColor = Muted };
    private readonly Label emptyGuests = new()
    {
        Text = "Comparte la IP y el código para invitar a alguien.", AutoSize = true, ForeColor = Muted, Padding = new Padding(2, 12, 2, 4)
    };

    private Control BuildGuestPanel()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Surface,
            Padding = new Padding(18), Margin = Padding.Empty, MinimumSize = new Size(0, 245)
        };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(Heading("Invitados"), 0, 0);
        var modes = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        modes.Controls.Add(guestCount);
        // Each guest's controller is a virtual Xbox pad: XInput for players 1-4, NextSync reads 5-8 from the xusb driver.
        modes.Controls.Add(new Label { Text = "Mandos de invitados: Xbox virtual", AutoSize = true, ForeColor = Muted, Padding = new Padding(12, 0, 0, 0) });
        panel.Controls.Add(modes, 0, 1);
        Smooth(guestList);
        guestList.Controls.Add(emptyGuests);
        guestList.SizeChanged += (_, _) =>
        {
            foreach (GuestCard card in guestCards.Values)
                card.Root.Width = GuestCardWidth();
            emptyGuests.MaximumSize = new Size(GuestCardWidth(), 0);
        };
        panel.Controls.Add(guestList, 0, 2);
        RefreshGuestCount();
        return panel;
    }

    private int GuestCardWidth() => Math.Max(190, guestList.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4);

    private void SetGuest(GuestSession guest, bool connected)
    {
        if (connected && !guestCards.ContainsKey(guest))
        {
            GuestCard card = CreateGuestCard(guest);
            guestCards.Add(guest, card);
            guestList.Controls.Add(card.Root);
            if (!guest.ApprovalPrompted && !closing && hostStop?.IsCancellationRequested != true)
                playHostNotice(HostNotice.JoinRequest);
        }
        else if (!connected && guestCards.Remove(guest, out GuestCard? card))
        {
            guestList.Controls.Remove(card.Root);
            card.Root.Dispose();
            if (!closing && hostStop?.IsCancellationRequested != true)
                playHostNotice(guest.WasKicked ? HostNotice.Expelled : HostNotice.Disconnected);
        }
        RefreshGuestCount();
    }

    private void ClearGuests()
    {
        foreach (Control card in guestCards.Values.Select(guestCard => guestCard.Root))
        {
            guestList.Controls.Remove(card);
            card.Dispose();
        }
        guestCards.Clear();
        RefreshGuestCount();
    }

    private void RefreshGuestCount()
    {
        emptyGuests.Visible = guestCards.Count == 0;
        guestCount.Text = $"{guestCards.Count} de {GuestSession.Limit} conectados";
        hostPad.Visible = hostVideo.Visible = hostExtras.Visible = guestCards.Count <= 1;
        if (guestCards.Count == 0)
        {
            hostPad.Text = "Sin mando remoto";
            hostVideo.Text = hostExtras.Text = "";
        }
    }

    private void RefreshGuestPerformance()
    {
        foreach ((GuestSession guest, GuestCard card) in guestCards)
        {
            guest.Upload.Sample(fpsInterval.Elapsed);
            UpdateGuestPerformance(guest, card, guest.TakeSentFps(fpsInterval.Elapsed));
        }
    }

    private static void UpdateGuestPerformance(GuestSession guest, GuestCard card, double? sentFps = null)
    {
        TimeSpan connected = guest.ConnectedAt == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(guest.ConnectedAt);
        card.Duration.Text = $"Tiempo conectado · {(long)connected.TotalHours:00}:{connected.Minutes:00}:{connected.Seconds:00}";
        GuestPerformance? sample = guest.Performance;
        string network = guest.SupportsPerformance ? "Red sin muestra" : "Red no reportada";
        if (sample?.RttMs is { } ms)
            network = $"Red {ms:0.0} ms";
        else if (guest.LastLatency?.RttMs is { } previous)
            network = $"Red {previous:0.0} ms (última)";
        string videoRate = sample is not null ? $"{sample.Fps:0} FPS"
            : sentFps is { } sent ? $"{sent:0} FPS enviados" : "FPS —";
        card.Performance.Text = $"{network} · {videoRate}";

        if (guest.VideoProfile is { } profile)
        {
            var effective = profile.Effective;
            string requested = profile.Requested.Fps != effective.Fps ? $" · pidió {profile.Requested.Fps} FPS" : "";
            if (card.LastProfile != effective)
            {
                card.LastProfile = effective;
                guest.Upload.Reset();
            }
            card.Profile.Text = guest.Upload.ShortfallMbps is { } delivered
                ? UploadMeter.Describe(delivered, effective.Mbps, Qualities.BandwidthOptions)
                : $"Perfil {effective.Height}p · {effective.Fps} FPS · {effective.Mbps} Mbps{requested}";
        }
    }

    private GuestCard CreateGuestCard(GuestSession guest)
    {
        var card = Smooth(new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 6, Width = GuestCardWidth(), Height = 212,
            Margin = new Padding(0, 10, 0, 0), Padding = new Padding(10), BackColor = Background
        });
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 40)); // Two lines when the connection falls short.
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var identity = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        identity.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
        identity.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var avatar = new Panel { Width = 34, Height = 34, Margin = Padding.Empty };
        avatar.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(Accent);
            e.Graphics.FillEllipse(brush, 1, 1, 30, 30);
            TextRenderer.DrawText(e.Graphics, System.Globalization.StringInfo.GetNextTextElement(guest.Name).ToUpperInvariant(), avatar.Font,
                new Rectangle(1, 1, 30, 30), Background,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        };
        identity.Controls.Add(avatar, 0, 0);
        identity.SetRowSpan(avatar, 2);
        identity.Controls.Add(new Label
        {
            Text = guest.Name, AutoEllipsis = true, UseMnemonic = false, Dock = DockStyle.Fill, Margin = Padding.Empty
        }, 1, 0);
        var online = new Label { Text = $"Conectado · {guest.Endpoint}", ForeColor = Accent, AutoSize = true, Margin = Padding.Empty };
        identity.Controls.Add(online, 1, 1);
        card.Controls.Add(identity, 0, 0);
        var duration = new Label { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var performance = new Label { Dock = DockStyle.Fill, Margin = Padding.Empty, AutoEllipsis = true };
        card.Controls.Add(duration, 0, 1);
        card.Controls.Add(performance, 0, 2);
        var profile = new Label { Dock = DockStyle.Fill, Margin = Padding.Empty, AutoEllipsis = true };
        card.Controls.Add(profile, 0, 3);

        var permissions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        GuestDevices initial;
        lock (guest.Gate)
            initial = guest.Permissions;
        AddPermission("Mando", GuestDevices.Pad, true);
        AddPermission("Teclado", GuestDevices.Keyboard, guest.CanManageDesktop);
        AddPermission("Mouse", GuestDevices.Mouse, guest.CanManageDesktop);
        card.Controls.Add(permissions, 0, 4);
        var kick = new Button { Text = "Expulsar", AutoSize = true, AccessibleName = $"Expulsar a {guest.Name}", Margin = Padding.Empty };
        StyleButton(kick);
        kick.ForeColor = Danger;
        kick.Click += async (_, _) =>
        {
            kick.Enabled = permissions.Enabled = false;
            online.Text = "Desconectando…";
            try { await guest.KickAsync(); }
            catch (AggregateException ex) { Trace.Note($"Error al expulsar a un invitado: {ex.Message}"); }
        };
        card.Controls.Add(kick, 0, 5);
        var result = new GuestCard(card, duration, performance, profile);
        UpdateGuestPerformance(guest, result);
        return result;

        void AddPermission(string caption, GuestDevices device, bool available)
        {
            var toggle = new CheckBox
            {
                Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, AutoSize = true, Enabled = available,
                AccessibleName = $"{caption} de {guest.Name}", Margin = new Padding(0, 3, 5, 1),
                Checked = available && initial.HasFlag(device)
            };
            toggle.FlatAppearance.BorderColor = Muted;
            toggle.FlatAppearance.CheckedBackColor = SelectedTint;
            toggle.FlatAppearance.MouseOverBackColor = Surface;
            void Update()
            {
                toggle.ForeColor = toggle.Checked ? Accent : Muted;
                toggle.Text = (toggle.Checked ? "✓ " : "× ") + caption;
            }
            Update();
            toggle.CheckedChanged += (_, _) =>
            {
                guest.SetPermission(device, toggle.Checked);
                Update();
            };
            permissions.Controls.Add(toggle);
        }
    }
}
