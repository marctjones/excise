# Releasing

Ask Marc once whether to do one full test run (`scripts/test-all.sh`). If the answer is no, run
`scripts/test-release.sh` and only the extras that match what changed. Say plainly what is
untested. When to stop a release is in
[`skills/excise-release/SKILL.md`](../skills/excise-release/SKILL.md).

Do not start `release.yml` by hand before the tag. The tag is the one package build.

## Before the tag

1. Check that the `CHANGELOG.md` entry matches what shipped and does not promise open issues.
2. Set the version. `set-version.sh` updates `Directory.Build.props`, `CHANGELOG.md` and the
   third-party licence list, which `release.yml` checks.

   ```bash
   scripts/set-version.sh <version>
   scripts/update-licenses.py --android              # the Android app's list; needs the Android workload
   git diff Excise.App/Assets/licenses Excise.Android/licenses LICENSES.md   # new, upgraded and removed components
   git commit -am "chore: <version>"
   ```

   Never put `[skip ci]` on this commit: it would also skip `release.yml` for the tag.
3. Push the commit to `develop`.

## Tag and publish

```bash
git tag -a v<version> -m "excise v<version>"
git push origin v<version>
```

The tag runs `release.yml`. It refuses a tag that disagrees with `Directory.Build.props` (#1627),
builds the macOS arm64 zip, the Windows installer and portable zip, the Linux amd64 and arm64
`.deb` and `.tar.gz`, and the Android app. It checks that each desktop package is Native AOT, that the bundled .NET runtime is not
older than the pin (#2103) and that each file matches its `.sha256`, then creates a **draft** release.

1. Check that the draft has every package and its `.sha256` file. The Android app needs the signing key in
   the repository's secrets, which `release.yml` names; without it the draft has no Android app.
2. Publish the draft by hand.
3. Move `main` to the release with `git push origin v<version>^{commit}:main`. `main` only ever
   fast-forwards to a release tag. Nothing enforces that, so read the command before running it.

The desktop builds are unsigned by choice (#1597; #1698 is the open re-decision), and the release notes say so.

## Native AOT platforms (#595)

Do not claim a platform that is not listed as shipped.

| RID | Status |
|---|---|
| `osx-arm64`, `win-x64`, `linux-x64`, `linux-arm64` | Shipped |
| `osx-x64` | Deferred (#705) |

## Encryption changes (#644)

A protected file that opens without its password is the worst failure here, and excise cannot be its
own judge of it. `EncryptionInteropGateTests` checks it with mutool, qpdf, Ghostscript and pdftocairo.
If a release changes the encryption writer or owner-password open, run it as
`scripts/test-release.sh --encryption`.
