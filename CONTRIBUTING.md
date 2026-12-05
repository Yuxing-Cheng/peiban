# Contributing

Thanks for looking. A few rules keep this project small and honest.

## Ground rules

- **No toolchain.** C# must compile with the .NET Framework 4 `csc.exe` that ships with Windows (C# 5). No NuGet, no dotnet SDK, no npm dependencies in the product. Node.js is used for tests and tools only.
- **Chinese user interface.** All text a user sees is Simplified Chinese. Code comments, commit messages and developer documentation are English.
- **Honest behaviour.** Unknown time is shown as unknown, never as zero; an unknown limit state never blocks; nothing is described as tamper-proof.
- **No family data.** Never commit records, pairing files, `config.json`, `family.json`, certificates, passwords, or a real family's computer and account names. Tests use invented names.
- **The deployed layout is a contract.** Installed computers know `FamilySync\` and `YouTubeUsage\extension\`; see "Layout" in `CLAUDE.md` before moving a shipped file.

## Before you send a change

```powershell
.\Test.ps1
```

It builds, checks C# formatting (`node tools/csfmt.cjs <files>` fixes it), and runs every automated test. JavaScript and CSS are formatted with Prettier (`npx prettier@3.3.3 --write <files>`).

Automated tests cannot cover real Roblox launches, real YouTube pages or a second computer. If your change touches those, say in the pull request what you tried by hand, using `docs/验收清单.md`.

## Where things are

`CLAUDE.md` describes the layout, each component and the reasons behind the design.
