using System.Security.Cryptography;

namespace RemotePlay;

// Tickets are issued inside the encrypted session and work once. Redeeming one ends the connection it was issued to,
// so the same guest never appears twice.
internal sealed class GuestResumption
{
    internal const int TicketSize = 24;
    private static readonly byte[] emptyTicket = new byte[TicketSize];
    internal static ReadOnlySpan<byte> EmptyTicket => emptyTicket;
    private const int Capacity = GuestSession.Limit * 8;
    private const long LifetimeMs = 120_000;
    private readonly Lock gate = new();
    private readonly Dictionary<string, (long Expires, GuestDevices Permissions)> tickets = [];

    private readonly Dictionary<string, (GuestSession Guest, TaskCompletionSource Ended)> active = [];
    private static readonly TimeSpan ReplaceLimit = TimeSpan.FromSeconds(8);

    internal void Track(byte[] ticket, GuestSession guest)
    {
        lock (gate)
            active[Convert.ToHexString(ticket)] = (guest, new(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    internal void Ended(byte[] ticket)
    {
        lock (gate)
            if (active.Remove(Convert.ToHexString(ticket), out var entry)) entry.Ended.TrySetResult();
    }

    internal async Task<GuestDevices?> ReclaimAsync(byte[] ticket, CancellationToken stop)
    {
        bool connected;
        (GuestSession Guest, TaskCompletionSource Ended) entry;
        lock (gate) connected = active.TryGetValue(Convert.ToHexString(ticket), out entry);
        if (connected)
        {
            await entry.Guest.ReplaceAsync().ConfigureAwait(false);
            try { await entry.Ended.Task.WaitAsync(ReplaceLimit, stop).ConfigureAwait(false); }
            catch (TimeoutException) { /* Still closing: ask for approval as for a new guest. */ }
        }
        return Take(ticket);
    }

    internal static byte[] Issue() => RandomNumberGenerator.GetBytes(TicketSize);

    internal GuestDevices? Take(ReadOnlySpan<byte> ticket)
    {
        lock (gate)
        {
            return tickets.Remove(Convert.ToHexString(ticket), out var grant) && grant.Expires > Environment.TickCount64
                ? grant.Permissions : null;
        }
    }

    internal void Remember(byte[] ticket, GuestSession guest)
    {
        if (guest.WasKicked)
            return;
        long now = Environment.TickCount64;
        lock (gate)
        {
            foreach (string expired in tickets.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray())
                tickets.Remove(expired);
            if (tickets.Count >= Capacity)
                tickets.Remove(tickets.MinBy(pair => pair.Value.Expires).Key);
            tickets[Convert.ToHexString(ticket)] = (now + LifetimeMs, guest.Permissions);
        }
    }
}

internal sealed class GuestResumeState
{
    internal byte[] Ticket { get; set; } = new byte[GuestResumption.TicketSize];
}
