# Security

## What Peiban protects, and what it does not

Peiban is a family tool, not a security product.

- It **does** protect the records in transit: computers pair with a one-time code, and sync over TLS 1.2 pinned to the record host's certificate, with a random token per computer. The sync and discovery ports are opened for the private local subnet only.
- It **does** store the parent password only as a salted PBKDF2 hash (600,000 iterations), and locks out after repeated wrong tries.
- It **does not** stop a child who shares the Windows administrator account from ending the program, disabling the extension or uninstalling it. Nothing in the program or its documentation should claim otherwise.
- Updates pushed from the record host are checked against SHA-256 hashes but are **not signed**. Whoever can change the program on the record host can change it on the other computers.
- Release installers are not code-signed yet.

## Reporting a problem

Please report a vulnerability privately through the repository's "Report a vulnerability" page (GitHub Security Advisories) rather than in a public issue. Include the version shown at the bottom of the 陪伴时光 window and the steps to reproduce.

Roblox launch arguments and logs can contain login tickets. Never paste them into an issue: mask long tokens first.

Problems of the kind "a child with administrator rights can turn it off" are a known limit, not a vulnerability. See `docs/标准账户设计.md` for the planned direction.
