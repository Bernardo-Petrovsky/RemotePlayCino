using System.Runtime.InteropServices;

namespace RemotePlay;

internal sealed partial class RemotePlayForm
{
    private readonly DiagnosticHistory diagnosticHistory = new();
    private readonly Label performanceRates = new() { AutoSize = true, Text = "En espera de una sesión." };
    private readonly Label performanceConnection = new() { AutoSize = true };
    private readonly Label performancePauses = new() { AutoSize = true };
    private readonly Label diagnosticExportStatus = new() { AutoSize = true };
    private readonly Button exportDiagnostics = new() { Text = "Exportar diagnóstico", AutoSize = true, Enabled = false };

    private Control BuildPerformanceCard()
    {
        TableLayoutPanel card = HostCard();
        card.Controls.Add(Heading("Rendimiento"));
        card.Controls.Add(StatusLine(performanceRates, card, TextColor));
        card.Controls.Add(StatusLine(performanceConnection, card, TextColor));
        card.Controls.Add(StatusLine(performancePauses, card, Muted));
        card.Controls.Add(Note("El informe incluye hasta 300 muestras recientes. Solo exporta métricas, sin IP, códigos, nombres, rutas ni registros originales.", card));
        StyleButton(exportDiagnostics);
        exportDiagnostics.Width = 190;
        exportDiagnostics.Margin = new Padding(0, 4, 0, 0);
        exportDiagnostics.Click += async (_, _) => await ExportDiagnosticsAsync();
        card.Controls.Add(exportDiagnostics);
        card.Controls.Add(StatusLine(diagnosticExportStatus, card, TextColor));
        return card;
    }

    private void RefreshPerformance(int windowMs, Size? size, double? rttMs)
    {
        var sample = PerformanceMetrics.Read(windowMs, rttMs, size?.Width, size?.Height);
        if (!clientConnected && guestCards.Count == 0 && sample.Encoded == 0 && sample.Decoded == 0 &&
            sample.CaptureGaps == 0 && sample.SendStalls == 0 && sample.ReceiveStalls == 0 &&
            sample.DecoderInputStalls == 0 && sample.VideoRestarts == 0)
        {
            SetText(performanceRates, "En espera de una sesión.");
            // Empty lines would leave blank rows in the card.
            performanceConnection.Visible = performancePauses.Visible = false;
            return;
        }
        performanceConnection.Visible = performancePauses.Visible = true;

        diagnosticHistory.Add(sample);
        exportDiagnostics.Enabled = true;
        string Rate(long frames) => $"{frames * 1000.0 / windowMs:0.0}";
        var rates = new List<string>(3);
        if (guestCards.Count > 0 || sample.Encoded > 0) rates.Add($"Codificados H.264 compartido ({Rate(sample.Encoded)} FPS)");
        if (clientStop is not null || sample.Decoded > 0)
        {
            rates.Add($"Decodificados ({Rate(sample.Decoded)} FPS)");
            rates.Add($"Mostrados ({Rate(sample.Displayed)} FPS)");
        }
        SetText(performanceRates, string.Join(" · ", rates));
        string network = sample.RttMs is double rtt ? $"{rtt:0.0} ms" : "—";
        SetText(performanceConnection, $"Red (ida y vuelta) {network} · Descartes del visor {sample.ViewerDrops} · Cola de envío llena {sample.HostQueueDrops}");
        SetText(performancePauses, $"Intervalo máximo entre cuadros · Codificador {sample.PeakEncoderOutputGapMs:0.0} ms · " +
            $"Decodificador {sample.PeakDecoderOutputGapMs:0.0} ms\n" +
            $"Avisos · Captura {sample.CaptureGaps} · Envío {sample.SendStalls} · Recepción {sample.ReceiveStalls} · Entrada del decodificador {sample.DecoderInputStalls} · Reinicios {sample.VideoRestarts}");
    }

    private async Task ExportDiagnosticsAsync()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Exportar diagnóstico",
            Filter = "Informe JSON (*.json)|*.json",
            FileName = "RemotePlayCino-diagnostico.json",
            AddExtension = true,
            DefaultExt = "json",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string json = diagnosticHistory.Export(Updater.Current);
        try
        {
            await File.WriteAllTextAsync(dialog.FileName, json, CancellationToken.None);
            diagnosticExportStatus.Text = "Diagnóstico guardado.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            diagnosticExportStatus.Text = "No se pudo guardar el informe. Elige otra ubicación.";
        }
    }

    private void FlashApprovalRequest()
    {
        var flash = new TaskbarFlash
        {
            Size = (uint)Marshal.SizeOf<TaskbarFlash>(), Window = Handle, Flags = 2, Count = 5
        };
        FlashWindowEx(ref flash);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TaskbarFlash
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags, Count, Timeout;
    }

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref TaskbarFlash info);
}
