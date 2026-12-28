namespace RemotePlay;

/// <summary>Public half of the maintainer's release key. tools/Firma writes this file; the private half never enters the repository.</summary>
internal static class UpdateKey
{
    // Empty until the maintainer creates the key. From then on, every update must be signed with it.
    internal const string Public = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEwtvyjWaYwmlEpbrbld5zVVjTIObBgoNhY/LslleOTXVz3rUDU4aHBAxWlV/i4RFAeXo+RFNCPQbrSQWaULHNAg==";
}
