# Security

RemotePlayCino is a beta remote-access application. Share only with people you trust and limit guest permissions to what is needed. An admitted keyboard/mouse guest can interact with applications available to the host session.

Use current Windows security updates. Build inputs are pinned for reviewability; review runtime, package and native dependency updates regularly. A successful build or analyzer run is not a security certification.

Current EXEs are unsigned. Verify the release SHA-256 before use; this is an integrity check, not publisher identification. The updater can also require an ECDSA P-256 signature from the maintainer (`RemotePlayCino.exe.sig`). The check starts with the first build that includes the public key in `remote-play/UpdateKey.cs`; the private key is kept outside GitHub. See [docs/firma-de-actualizaciones.md](docs/firma-de-actualizaciones.md).

Planned SignPath signing is inactive until acceptance and a verified signing run.

Do not attach credentials, access codes, private addresses or unredacted logs to public issues. For a suspected vulnerability, open a minimal issue requesting a private contact channel without publishing exploitation details or personal data. This repository does not claim a separate security mailbox.
