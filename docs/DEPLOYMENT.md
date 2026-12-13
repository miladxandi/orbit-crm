# Orbit CRM — deployment

Everything here is read out of the repository: `src/Orbit.Api/Program.cs`,
`src/Orbit.Web/Program.cs`, `src/Orbit.Infrastructure/OrbitServices.cs`,
`src/Orbit.Infrastructure/Data/DbBootstrap.cs`, `DbSeeder.cs`, `Data/Migrations/`, plus the two
`appsettings.json` files. Configuration variable names are the ones in `.env.example`.

## 1. Publish

Framework-dependent (needs the .NET 10 runtime / ASP.NET Core runtime on the host):

```bash
dotnet publish src/Orbit.Api/Orbit.Api.csproj -c Release -o publish/orbit-api
dotnet publish src/Orbit.Web/Orbit.Web.csproj -c Release -o publish/orbit-web
```

Self-contained single file, e.g. for a Windows server with no runtime installed:

```bash
dotnet publish src/Orbit.Api/Orbit.Api.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -o publish/orbit-api-win
dotnet publish src/Orbit.Web/Orbit.Web.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -o publish/orbit-web-win
```

### 1.0.1 Linux single-file bundles (`builds/linux/`)

Same shape for the Linux server, built on the development machine with the SDK from `global.json`
(`10.0.404`), plus one flag that was missing until 2026-12-13 — see the runtime-band note below:

```bash
dotnet publish src/Orbit.Api/Orbit.Api.csproj -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
  -p:RuntimeFrameworkVersion=10.0.16 -o builds/linux/api
dotnet publish src/Orbit.Web/Orbit.Web.csproj -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true \
  -p:RuntimeFrameworkVersion=10.0.16 -o builds/linux/web
```

`builds/chain-drawer-fix.ps1` passes that version by reading `<OrbitLibsSdk>` out of `Directory.Build.props`, so
there is one number in the repo and the log carries `RUNTIMEFRAMEWORKVERSION=` for the run. Why it is load-bearing:
**a self-contained bundle embeds the runtime inside the binary**, so the version installed on the build box or on
the server is irrelevant to what ships. Before this flag, `Orbit.Api.deps.json` recorded
`runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/10.0.15` + `Microsoft.AspNetCore.App.Runtime.linux-x64/10.0.15`
— the last band SDK `10.0.404` knows — and 10.0.15 is exactly what two high-severity, remotely triggerable DoS
advisories cover: `GHSA-jhxf-6qff-p2jg` (CVE-2026-128145, crafted JSON/CBOR, CVSS 7.5) and `GHSA-rqwp-67g9-2w53`
(CVE-2026-136568, ASP.NET Core validation). Both are patched in 10.0.16. After the re-publish, both `deps.json`
files list `10.0.16` for both runtimepacks, and `dotnet list Orbit.sln package --vulnerable --include-transitive`
answers "no vulnerable packages" for all nine projects. The second advisory's other carrier, the out-of-band
`Microsoft.Extensions.Validation`, went to 10.0.16 on its own once `Microsoft.AspNetCore.Components.Web` was bumped;
the first one did **not** — `Microsoft.Bcl.Cryptography` stays at 10.0.2 through EF Core unless it is pinned, so
`Orbit.Infrastructure` now references it directly. Measured residual: `Orbit.Api` ships `Microsoft.Bcl.Cryptography`
10.0.16, `Orbit.Web` ships `11.0.0-rc.3.26522.148` (the pre-existing pin in `Orbit.ApiClient`/`Orbit.Web`, above the
vulnerable range).

Measured output of the current cut (chain 2026-12-13 15:09:50 → 15:21:13, the `1.0-17` / `1.0.17` run, log
`builds/chain-drawer-14050922-150950.log`; its tree adds the dashboard conversion-funnel card to what `1.0-16`
shipped — messaging, demo mode, the relationship graph, one sentence per error): `builds/linux/api/Orbit.Api`
**60,375,165 B `856ef36a5485d314d801781ef3c036fc68f6dc0b23c8683dc0dfa720af101863`** (mtime 15:10:44) and
`builds/linux/web/Orbit.Web` **53,065,640 B `f387385c309379e758e7b5acf8e1be83c644a6c76a919f5b26f38e915df7170f`**
(mtime 15:11:45). Both moved, even though only `Orbit.Ui` really changed this time: the API is re-published on every
run precisely so a server-side edit can never ride along unrebuilt, which is the whole point of the script header.
`builds/linux.zip` **101,165,748 B `93b96a18655c44768ed1bcf88478e8687395f85f5bb5d4d78f4105e4531c88ef`**
(`zipEntries=79`, `backslashEntries=0`, `EXCLUDED api\appsettings.Development.json`), `builds/linux/SHA256SUMS.txt`
8,230 B `30f3fbd0eae304f60f04696a015fe90d78c138225cabeda56e87beb058b41fec` with `sumsRows=78`. All six steps
`EXIT=0`, every artefact `fresh=True`, `RUNTIMEFRAMEWORKVERSION=10.0.16`, and no `error` / `warning CS` /
`Build FAILED` line anywhere in the log. `sumsRows=78` is not a regression against the 84 of `1.0-15`: the sheet was
diffed against the tree file by file (78 files under `builds/linux`, 78 rows, empty diff in both directions), so the
count describes what the publish emitted rather than what was dropped — compare a deployed tree, never a row count.
Note that this run began with both dev hosts stopped, as the chain header asks; the `1.0-15` run left `Orbit.Api`
(5080) and `Orbit.Web` (5180) up for the whole chain and still measured correct, because every step here publishes
`-c Release`, and a Release publish touches neither the Debug output nor the loaded assemblies — measured, not assumed.
The historical wrinkle that still needs a human check: a `linux-web` step can find the single file already up to date
(published moments earlier from the same tree) and MSBuild skips the bundling, printing `fresh=False` for an artefact
that is in fact correct. Freshness is therefore never proven by the clock alone — see the stylesheet rule below.
The server side is
**two processes, therefore two binaries** — and only the web one rebuilds when `Orbit.Ui` changes. That is not a
convention here, it is measured: a UI-only fix leaves the API hash untouched, so if the web binary is what you
replaced, the API never needed a restart.

The web binary hash is the *code*, not the *stylesheet*: `Orbit.Ui` ships its Razor pages inside the single
file, but its `wwwroot` rides along as loose files under `web/wwwroot/_content/Orbit.Ui/`. A CSS-only change
therefore leaves `web/Orbit.Web` byte-identical and only
`web/wwwroot/_content/Orbit.Ui/css/orbit-ui.css` moves — checking the binary hash alone would report "nothing
changed" on a stylesheet fix. `SHA256SUMS.txt` covers the loose file, so `sha256sum -c` is the honest check.
**The precompressed siblings move with it and must be checked too**: the `1.0-17` run wrote
`orbit-ui.css` 70,286 B `f72a6fe6133e00ecb4b164723b02a110997e9fcd107814a29cbb8e19a303b1a4`,
`orbit-ui.css.gz` 18,535 B `1da81d42f45ee0068de5448aa4a431588e027d878de0cce686206917fdecb05d` and
`orbit-ui.css.br` 15,726 B `b4944aa37af525d07c165f0701e4c835bfb8b29b45e87a89607feed3d4a811cd`
(rows in the 78-row `SHA256SUMS.txt`); the loose file hashes exactly like
`src/Orbit.Ui/wwwroot/css/orbit-ui.css` and **both** siblings decode byte-identical to it, re-measured for this cut
through `GZipStream` and `BrotliStream` — 70,286 B and `f72a6fe6…` for each. nginx on the box can serve the
compressed variant, so a stale `.gz` would ship the old layout while the loose file looked correct. The stylesheet
did not grow in this cut (the funnel card is Razor only): the copy under `builds/windows/app` still carries mtime
10:32:20, *older* than the 15:18 publish, and that is fine — hash identity is the proof, the clock is not.

The same pass also proves the *code* rather than trusting the archive. A single-file bundle compresses its payload,
so nothing inside `Orbit.Api` is greppable — exactly the limit already written down for the APK in §2 — and the
honest target is the freshly built DLL the publish consumed. Checked in
`src/Orbit.Api/bin/Release/net10.0/linux-x64/Orbit.Api.dll`, `…/Orbit.Infrastructure/bin/Release/net10.0/…` and
`…/Orbit.Ui/bin/Release/net10.0/Orbit.Ui.dll`: `DemoReadOnlyFilter`, `DemoWritesAllowed`, `DemoWriteGuardInterceptor`,
`demo_readonly`, `نسخه نمایشی`, `MessagingService`, `SmsIrGateway`, `ResendGateway`, the
`20261212130903_Messaging` migration, `DemoRole`/`IsDemo`/`DemoNotice`/`auth-role` and both messaging dialogs are all
in the shipped assemblies (31/31). Literals are UTF-16 in `#US` behind a length prefix, so each needle is searched on
all three byte views — a latin1-only grep misses the inlined `const` strings and reports a false regression.

Two things that clean run exposed, both now fixed in the tooling rather than by hand:

- `dotnet publish` copies `appsettings.Development.json` (local signing key + empty-root-password connection
  string) into the output, so a re-publish re-adds the file that had been deleted from the bundle.
  `builds/repack-linux.ps1` now deletes every `appsettings.Development.json` under `builds/linux/` before hashing
  and prints `EXCLUDED …`, so it can never ship again.
- `aapanel/start-web.sh` and `aapanel/start-api.sh` resolved `URLS` **before** reading `orbit.env`, which made
  `ORBIT_WEB_URLS` / `ORBIT_API_URLS` written in that file silently ignored. They now capture the outer
  `ASPNETCORE_URLS` first, parse the file, and resolve afterwards: the `ORBIT_*_URLS` knob works, and a stale
  `ASPNETCORE_URLS` inside `orbit.env` still cannot move the port away from what nginx proxies (1322 web, 1323
  api). Verified with a fake binary: `url=http://127.0.0.1:1999` from the file, `…;port=3306;database=…` intact,
  dotted keys routed through `env`, quotes and CRLF stripped.

Which binary carries which change is fixed by the project graph, not by what you edited: `Orbit.Ui` and
`Orbit.Web` reference `Orbit.Application` and `Orbit.ApiClient` but **not `Orbit.Infrastructure`**, so a service
change (`TelefonchyGateway`, any repository, the ingestor) reaches the server **only** through
`builds/linux/api/Orbit.Api`. Publishing the web bundle alone ships the old API silently — `builds/chain-drawer-fix.ps1`
now publishes both every run for exactly that reason.
Both are ELF `x86-64` for glibc; `chmod +x` after transfer (Git/NTFS drops the exec bit) and
`apt install libicu72` / `dnf install libicu` on the host, because `InvariantGlobalization=false` (§1 notes).

If the bundle is handed over as `builds/linux.zip`, that zip has to be written by .NET Core tooling
(`pwsh 7` `Compress-Archive`, or `ZipFile::CreateFromDirectory` from `pwsh 7`). Windows PowerShell 5.1 runs
on .NET Framework, and both `Compress-Archive` and `ZipFile` there put **backslashes** in the entry names
(`api\Orbit.Api`). `unzip` on Linux accepts the archive without complaining but treats the whole string as a
flat file name, so the tree arrives as two files named `api\Orbit.Api` and `web\Orbit.Web`, `chmod +x` finds
nothing, and the paths in §1.1 and §5 do not exist. Measured on this build: 74 entries, `api\…`-style
entries = 0, `api/Orbit.Api` and `web/wwwroot/Orbit.Web.styles.css` present.

What has to sit **next to each binary** — the runtime is folded in, the loose files are not:

| File | Why |
| --- | --- |
| `api/appsettings.json` | not embedded in the bundle (verified against the extracted layout); env vars still override it |
| `api/Orbit.Api.pdb` | optional, readable stack traces in journald |
| `web/appsettings.json` | same reason |
| `web/Orbit.Web.staticwebassets.endpoints.json` | the static-asset manifest; without it `_content/…`, `styles.css` and `_framework/blazor.web.js` 404 |
| `web/wwwroot/` | 54 files (fonts, `sw.js`, `manifest.webmanifest`, `offline.html`, icons, apexcharts) |

`api/appsettings.Development.json` is **removed from the staged folder on purpose** (`dotnet publish` copies
it: it sits in the project, is git-ignored, and carries the local `Orbit:Auth:SigningKey` plus a root/empty
password connection string). `ASPNETCORE_ENVIRONMENT=Production` would ignore it anyway, but a file with a
working dev signing key has no reason to be on a public host. If an older bundle was already uploaded, delete
`$SITE/api/appsettings.Development.json` — nothing reads it in production, so the API keeps running.

`IncludeAllContentForSelfExtract=true` was tried for the web host and does **not** fold `wwwroot` into the
single file — the publish output still carries the folder. So `Orbit.Web` is one executable plus its asset
folder, not literally one file.

`api/appsettings.Development.json` is deliberately **not** staged: it exists on this development machine,
carries the local `Orbit:Auth:SigningKey`, and ASP.NET Core would ignore it under
`ASPNETCORE_ENVIRONMENT=Production` anyway.

Runnability was proven on the win-x64 build of the identical source (port 5090, throwaway schema): boots,
migrates, serves `/health`, `/swagger/v1/swagger.json` (200, 101 paths, 141 schemas), login, `/api/leads`,
`/api/dashboard`. The **linux-x64 binary itself is build-verified only** — this machine has no glibc Linux
runtime to execute it under (the only WSL distro is the musl-based `docker-desktop`).

**Swagger was broken until this build.** `/swagger/v1/swagger.json` answered 500 because Swashbuckle's
default schemaId is the bare type name, and two names collide in this API: `PagedResult<T>` closes over
several item types, and `AccountsController`/`LeadsController` each nest an `AssignRequest`.
`gen.CustomSchemaIds(SchemaId)` in `src/Orbit.Api/Program.cs` qualifies generics as
`PagedResultOfActivityDto` and nested types as `LeadsController.AssignRequest`; every top-level DTO keeps
the short name. Any bundle published before 2026-12-06 has the 500.

Notes that come from the build files rather than convention:

- `global.json` pins SDK `10.0.301` with `rollForward: latestPatch`. It stays in the 3xx band because that
  is the band whose workload manifests exist here — see the Android note below. Do not "restore" it to a
  4xx SDK: every mobile build fails again with `NETSDK1147`.
- `Directory.Build.props` sets `WarningsAsErrors = nullable`, so a new nullable warning fails the
  Release build.
- `InvariantGlobalization` is deliberately `false` — the app calls
  `CultureInfo.GetCultureInfo("fa-IR")` and uses `PersianCalendar`. Do **not** publish with
  `-p:InvariantGlobalization=true` and do not remove ICU on Linux; Persian digits, Jalali dates and
  sorting break.
- `Orbit.Maui` multi-targets `net10.0-android`, `net10.0-ios` and `net10.0-windows10.0.19041.0`
  (`WindowsPackageType = None`, i.e. unpackaged desktop) and is deployed through Visual Studio / the
  MAUI toolchain, not through the two publish commands above. See §1.1 for the store builds.
- The Android target needs the `android` workload **for the SDK band in `global.json`**. A machine that
  has MAUI through Visual Studio can still fail with `NETSDK1147: the following workloads must be
  installed: android`, because the packs install into `C:\Program Files\dotnet` and the CLI asks for
  elevation:

  ```powershell
  dotnet workload restore src/Orbit.Maui/Orbit.Maui.csproj   # elevated terminal
  ```

  Measured on the development machine (2026-12-07): `C:\Program Files\dotnet\sdk-manifests` holds the bands
  `7.0.100`, `8.0.100`, `9.0.100`, `10.0.100`, `10.0.300`, `11.0.100-*` — no `10.0.400` — so a 4xx SDK
  (`10.0.400`, `10.0.401`, `10.0.404`, all installed) resolves **no** android manifest and fails with
  `NETSDK1147` even though every pack is on disk under `C:\Program Files\dotnet\packs`
  (`Microsoft.Android.Sdk.Windows`, `Microsoft.Android.Ref.34/35/36/37`, `Microsoft.Maui.Sdk`). From the
  repo root with the pin at `10.0.301`, `dotnet workload list` reports `android 36.1.69/10.0.100` and
  `maui 10.0.20/10.0.100`, and `dotnet publish -f net10.0-android` completes. The alternative to the pin is
  the elevated `dotnet workload install android ios` above, which creates the `10.0.400` manifests; until
  that has run, `global.json` must stay in the 3xx band.

## 1.1 Mobile release builds (`ir.admetrix.orbit` on Android/Windows, `com.anardonii.orbit` on iPhone)

Two identities, deliberately: `ir.admetrix.orbit` is the Android package that is already installed on phones, so it
never moves; the iPhone build uses `com.anardonii.orbit`, set by the iOS-only `<ApplicationId>` override in
`src/Orbit.Maui/Orbit.Maui.csproj` and mirrored in `CFBundleIdentifier` in `Platforms/iOS/Info.plist`, in
`Platforms/iOS/Entitlements.plist`, and in `ipa-serve/manifest.plist` (MAUI derives the Android package from the
shared `ApplicationId`, so `AndroidManifest.xml` carries no `package` attribute).

**Android** — signed Android App Bundle, built on Windows:

```bash
dotnet publish src/Orbit.Maui/Orbit.Maui.csproj -f net10.0-android -c Release
```

Produces, under `src/Orbit.Maui/bin/Release/net10.0-android/publish/`: `ir.admetrix.orbit-Signed.aab`
(the Play Store upload, ~34 MB), `ir.admetrix.orbit-Signed.apk` (same build, arm64 only, for installing over
`adb install`) and `mapping.txt` — keep that file with the release, it is what de-obfuscates an r8 stack trace
in the Play console. Verified on this machine (build-tools 37):

```bash
apksigner verify --print-certs ir.admetrix.orbit-Signed.apk
# V3.0 Signer: certificate DN: CN=Milad Xandi, OU=Software, O=Xandi Interactives, L=Tehran, ST=Tehran, C=IR
# V3.0 Signer: certificate SHA-256 digest: 058a624bb8efb5aefd74d576a6b6d80cfb8a7833781062c12e7b41fe91315137
```

— the `miladxandi` key of that keystore, and the bundle's own `androidManifest.xml` carries the package
`ir.admetrix.orbit` (plus the derived `ir.admetrix.orbit.fileProvider`). `apksigner` reads APKs, so verify
the `.aab` through the sibling `.apk` or with `bundletool`.

Nothing has to be added on the command line: the Release profile is in the project. Signing defaults live
there as overridable properties (the same shape the other hybrid app on this machine uses), so a build agent
can pass its own keystore and the secret need not stay in the file:

| Property | Default in the project |
|---|---|
| `AndroidOrbitKeyStore` | `miladxandi.keystore` (PKCS12, one key `miladxandi`, next to the `.csproj`) |
| `AndroidOrbitKeyAlias` | `miladxandi` |
| `AndroidOrbitStorePass`, `AndroidOrbitKeyPass` | the development password kept in the `.csproj` — override with `-p:AndroidOrbitStorePass=…` |

Plus `AndroidPackageFormat=aab`, `AndroidDexTool=d8`, `AndroidEnableMultiDex=true`,
`RuntimeIdentifiers=android-arm64`.

**There is deliberately no `AndroidLinkTool`.** The project used to set `r8` in Release and release builds
crashed on a phone before any UI existed:

```
android.runtime.JavaProxyThrowable: [System.TypeInitializationException]:
  The type initializer for 'Microsoft.Maui.Controls.VisualElement' threw an exception.
   at Microsoft.Maui.Controls.AppHostBuilderExtensions.RemapForControls(BuilderContext)
   ... Microsoft.Maui.Hosting.MauiProgram.CreateMauiApp
   at crc6488302ad6e9e4df1a.MauiApplication.onCreate(MauiApplication.java:27)
```

That is the R8-without-keep-rules failure reported upstream as
[dotnet/android#10138](https://github.com/dotnet/android/issues/10138) and
[dotnet/maui#25142](https://github.com/dotnet/maui/issues/25142); the workaround each reporter found is to
disable R8, and the MAUI team confirms the required proguard rules are not generated for C# code yet. The
`mapping.txt` of the crashing build shows what it removed — 22 classes fully deleted
(`androidx.core.content.ContextKt`, `androidx.lifecycle.ViewModelProviderGetKt`,
`androidx.savedstate.SavedStateKt__SavedStateKt`, `kotlin.reflect.KClassesImplKt`,
`kotlinx.serialization.encoding.{Decoding,Encoding}Kt`, …), all Java/Kotlin only, because the managed linker
stays off (see the note at the end of this section) and R8 therefore never saw the C# side. So it bought no
managed size and cost the launch path. `d8` still dexes everything, and multi-dex stays enabled.

If R8 is re-enabled, do it against a device run, not a `classes.dex` grep: the presence of
`Lcrc64…/MainActivity` or `Lmono/android/Runtime` proves only that the class is *declared*. A `CreateMauiApp`
failure is logged under tag `OrbitStartup` by the try/catch in
[`Platforms/Android/MainApplication.cs`](../src/Orbit.Maui/Platforms/Android/MainApplication.cs), which is the
only way to see the inner exception (the Java-side `FATAL EXCEPTION` truncates it).

**Installing the release build on a phone.** The signed APK is the testable artifact; it is staged outside the
build tree so a rebuild does not sweep it away:

```bash
builds/android/orbit-1.0-17-arm64-release.apk   # 37,165,979 B — no R8, staged 2026-12-13 15:18
sha256 1b700b56479ec15142fbb70f0787cf3e01ff4c0599969bb7d1c052dc6325925f
builds/android/orbit-1.0-17.aab                 # 36,705,865 B — same run, 15:17
sha256 fac6cc83969355da6279a9c0dc4d0e6bf1d2a0ee80bab2893b2f0f605e42db98
builds/android/orbit-1.0-16-arm64-release.apk   # 37,165,979 B — no R8, staged 2026-12-13 11:06
sha256 a07cca0bd84a7f370cd40c4dea1cc5bbeac939eb8bff18058adba258ebc2f348
builds/android/orbit-1.0-16.aab                 # 36,705,196 B — same run, 11:05
sha256 40290e950175e0659a59c360eb52de732bf67f747626373104ddd56d918f17f8
builds/android/orbit-1.0-15-arm64-release.apk   # 37,153,691 B — no R8, staged 2026-12-13 09:02
sha256 1508a5338871846831d93e65746302c41bc263d6a202b533d3838f112147ea95
builds/android/orbit-1.0-15.aab                 # 36,693,621 B — same run, 09:02
sha256 854048fb563953c2750369aa39a79829f4cb201990ac50327b8ad7b2455402aa
builds/android/orbit-1.0-14-arm64-release.apk   # 37,601,837 B — no R8, staged 2026-12-08 17:48
sha256 904999f853d321ef4b503e17db4fce559fc6140e99b2caacb09554d268c0fe5f
builds/android/orbit-1.0-14.aab                 # 37,146,146 B — same run, 17:48
sha256 dd335785ab0a6b7ab49099eb702f8c011b8dbfc23de8f0cb28cf4b2848895874
```

`1.0-17` is `versionCode 17` and the first client carrying the **conversion funnel card on the dashboard**
(`src/Orbit.Ui/Pages/Home.razor`). Its APK is 37,165,979 B — the same *size* as `1.0-16`'s package and a different
hash, which is exactly why size is never the proof. The card is proven by the `Body` literal of its empty state
sitting at offset 596,000 of the UTF‑16 `#US` heap of the assembly the package consumed
(`src/Orbit.Maui/obj/Release/net10.0-android/android/assets/arm64-v8a/Orbit.Ui.dll`, 1,425,408 B, mtime 15:15:32,
`apkMtime=15:18:08`, so `dllBeforeApk=True`); the same literal is at 1,528,158 of the `win-x64` publish assembly
(3,842,048 B, 15:19:20) that `orbit-1.0.17-win-x64-setup.exe` wrapped at 15:21:01. On the `1.0-17` APK
`builds/check-packaged-css.ps1` reports `entry=70286 chars=70161`, `source=70286B identical=True`, packaged and source
sha256 both `f72a6fe6…a303b1a4`, the scoped bundle `Orbit.Ui.7z709ys2of.bundle.scp.css` at 18,454 B with all seven
`RelationshipGraph` needles `True`, plus `GONE picker min-inline-size: 100% => True` and `GONE cards space-between
=> True`; `builds/check-packaged-razor.ps1` returns every literal `True` and no `False`. A caveat that cost a false
alarm here: Razor keeps **attribute** string literals in `#US`, but not markup *text* nodes, so a Persian label written
as element content (the card's «گزارش کامل» link) measures `-1` even in a correct build — established by running the
same search against labels that predate this change. Standing needles are attribute literals.

`1.0-16` is `versionCode 16`, the client twin of the §1.0.1 cut that shipped the messaging channels, demo mode, the
relationship graph and the one-sentence error rule; nothing iOS-side was built for it.

`1.0-15` is `versionCode 15` (`aapt2 dump badging`: package `ir.admetrix.orbit`, `versionName 1.0`,
`platformBuildVersionCode 36`) and is the client twin of the server cut in §1.0.1: the demo seat on the login
screen, the `.demo-strip` banner, the sms.ir/Resend messaging tabs and the MCP registration guard. It is **448 KB
smaller** than `1.0-14`, which is worth saying out loud because a smaller package is normally read as "content
went missing": the stylesheet entry inside it is *larger* (69,566 B vs 67,750 B) and byte-identical to the source,
and the Razor needles below cover the new features, so nothing UI-side was lost. Do not use size as the proof.

`1.0-14` is `versionCode 14` (`aapt2 dump badging`: package `ir.admetrix.orbit`, `versionName 1.0`,
`native-code: arm64-v8a`) and adds the two UI defects found after `1.0-13`: **every dropdown now sized by the anchor
rule** (§1.1 «The dropdown rule») and the **API-key modal that would not close** (a JS interop name that did not
exist threw out of the handler, halted the Blazor circuit, and left the modal open with every close path dead — the
copy calls are now wrapped and degrade to a toast). It carries everything `1.0-13` had: the client half of «set the
login destination» — the hybrid login screen shows `سرور: <api base url>` with a «تغییر نشانی» link into `/device`
(`IAppHost`, registered as `NativeAppHost` by `MauiProgram` and as the silent `BrowserAppHost` in the web host, so a
browser never renders the row) — plus the `CallAnalysis` card in the call and customer detail, the «وب‌هوک‌ها» and
«کلیدهای API» tabs plus «دریافت نرخ» in `/settings`, and before that the KPI empty tracks, the shared filter-bar
baseline, the `.input-affix` unit chip, the phone permissions-matrix overflow below, and the `/pipeline`
circuit-death fix from `1.0-8`.

The packaged stylesheet is the proof, never the file name: `builds/check-packaged-css.ps1` (there is no `unzip` on
this box, so it reads the zip entry through .NET) reports
`builds/android/orbit-1.0-15-arm64-release.apk  entry=69566 chars=69445` for
`assets/wwwroot/_content/Orbit.Ui/css/orbit-ui.css`, and since 2026-12-13 it also hashes the entry against the
source file rather than trusting that length: `source=69566B identical=True` with
`packaged sha256 = source sha256 = c64ebf27…a23d` — the same three-way identity as the loose file in the linux
bundle (§1.0.1) and the tree under `builds\windows\app` (§1.4), all from one `src/Orbit.Ui/wwwroot/css` file.
Entry length alone would pass on a stylesheet that merely *looks* current.
All 26 needles are `True` for `1.0-15`, including the three new demo ones (`.demo-strip {`,
`background: var(--warning-pale);`, `.auth-demo-note {`), and `GONE picker min-inline-size: 100% => True`,
`GONE cards space-between => True`. The `1.0-14` run measured the same way at **67,750 B, sha256 `ca2e7f02…`,
byte-identical to `src/Orbit.Ui/wwwroot/css/orbit-ui.css`** — with `anchor-name: var(--orbit-field, none)`,
`position-anchor: var(--orbit-field, auto)` and `min-inline-size: anchor-size(width)` all `True`,
`GONE picker min-inline-size: 100% => True`, and every earlier needle (`.auth-server`, the `.table-wrap` rule, …)
still true. The Razor side is proven the same way, against the exact assembly the APK consumed
(`src/Orbit.Maui/obj/Release/net10.0-android/android/assets/arm64-v8a/Orbit.Ui.dll`, 1,291,264 B, mtime 17:46:11,
i.e. before the 17:48:41 package). For `1.0-15` that line reads
`apk=orbit-1.0-15-arm64-release.apk apkMtime=2026-12-13T09:02:38 dll=1405952B dllMtime=2026-12-13T09:00:01
dllBeforeApk=True` and all 31 rows are `True`: the earlier set plus six needles added for this cut —
`demo: login sentence` (built from code points), `demo: login note class`, `demo: notice member`,
`demo: IsDemo read`, `demo: role picker`, `messaging: resend`. The demo feature is what this release is *for*, so
its literals are part of the standing set: a client built from a tree that predates them must fail this script
rather than pass on the older needles. `builds/check-packaged-razor.ps1` finds `CallAnalysis`, the failed-analysis
sentence, «دریافت نرخ», «وب‌هوک‌ها», «کلیدهای», the four login needles (`auth-server`, `/device`, «تغییر نشانی»,
«سرور:») and the anchor names (`--orbit-field`, `--pipeline-owner`), and reports the `_form.FullName` /
`max-width:340px` leaks **and `orbitUi.media.copy`** GONE. **For the next cut the login needles change**: the
server switch lives on the login card itself (§1.1 «The address is movable while the app runs»), so
`check-packaged-razor.ps1` now looks for `auth-server`, «سرور پیش‌فرض», «نشانی سرور», «ذخیره و اتصال» and «سرور:»,
and expects `/device` and «تغییر نشانی» to be **absent** from `Orbit.Ui.dll` — proven against the Debug assembly of
2026-12-12 (1,509,376 B): all five needles `True`, both retired strings `GONE => True`. Two cuts before `1.0-11` were thrown away for exactly that
reason — the `1.0-9` run of 09:29 and the `1.0-10` run of 09:54 both started before their CSS edit landed (09:27 and
10:09), so each packaged the *previous* stylesheet while its own mtime looked fresh. An earlier `60,353` figure in
this section was a character count, not a size. `1.0-1` … `1.0-16` stay on disk; send `1.0-17` to anyone holding an
earlier one, because Android refuses a same-or-lower `versionCode`.

**Which .NET runtime the clients ship, and why it is not the server's number.** §1.0.1 pins the linux bundles to
runtime 10.0.16 with `-p:RuntimeFrameworkVersion`. Neither MAUI client carries that flag, and this is measured, not
a gap in the scripts. `-p:RuntimeFrameworkVersion=10.0.16` fails MAUI restore outright: the property is applied to
the whole *platform* pack family, so it asks for `Microsoft.Android.Runtime.36.android` version 10.0.16 (NU1102 —
that family is versioned 36.1.x, see `C:\Program Files\dotnet\packs`) and duplicates `Microsoft.Windows.SDK.NET.Ref`
as `[10.0.16]` against `[10.0.19041.57]` (NU1505). `-p:MicrosoftNETCoreAppRuntimePackageVersion=10.0.16` on the
Windows target restores and exits 0 but is **inert**: `Orbit.Maui.deps.json` still records
`runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.15` and `System.Private.CoreLib.dll` still reports
`10.0.1526.53008`. Both scripts now say so in comments, because a green exit code here is the trap.
What that means for the two advisories, per installed client:
the out-of-band half is patched — `Microsoft.Extensions.Validation.dll` and
`Microsoft.AspNetCore.Components.Web.dll` ship `10.0.1626.57010`, because those arrive as ordinary
`PackageReference`s through `Directory.Build.props` and the bump flows automatically. The in-box half is not:
`System.Text.Json.dll` is `10.0.1526.53008`, so GHSA-jhxf-6qff-p2jg still applies to the client runtime, and the
only way to move it is a newer SDK/workload band (`dotnet workload update` or an SDK whose band maps to 10.0.16),
not a build flag. Accepted deliberately for `1.0-15`/`1.0.15`: the remotely triggerable surface is the API and web
host, which do ship 10.0.16, and a client parses JSON from its own server. Re-measure this paragraph on any cut that
changes the SDK band — and read it back out of `deps.json` plus the DLL version resources, never off a flag.

**The dropdown rule («حداقل عرض = فیلد، دقیقاً زیر/بالای فیلد، حداکثر = بزرگ‌ترین مقدار»).** Measured before the
fix, Chromium 158, viewport 1902×984, field 537 px: `select::picker(select)` carried `min-inline-size: 100%`, and a
percentage on that pseudo-element resolves against the **viewport**, so the «درصد احتمال» list painted
`x=964..1900 (w=937)` and a long-option list `x=404..1900 (w=1497)`. The rule that replaced it (orbit-ui.css:594 and
:626-629) names each `<select>` as a position anchor through a per-element custom property —
`anchor-name: var(--orbit-field, none)` on the field, `position-anchor: var(--orbit-field, auto)` +
`inline-size: max-content` + `min-inline-size: anchor-size(width)` +
`max-inline-size: calc(100vw - 2 * var(--sp-4))` on the picker. The name must be **per select**: a shared
`anchor-name` in CSS resolves to the last select in tree order, and the implicit anchor (`position-anchor: auto`)
makes `anchor-size(width)` compute to 0 px. Markup carriers: `SelectField.razor`, the five boxes of
`JalaliDateField.razor` (`Anchor(char)`), the per-card move list in `KanbanBoard.razor`, and the two `/pipeline`
filters — `grep '<select'` over `src` returns exactly those five files. Variants tried and rejected: `contain: layout`
(no effect), a shared `anchor-name` (mis-anchors), `inline-size: max-content` alone (no floor),
`container-type: inline-size` + `100cqi` (floor is the content box only, and inline-size containment risks the
`flex: 0 1 auto` filter-bar selects). Measured after the fix, real mouse activation via CDP on the Release scratch
host: stage field `x=526 w=425` → popup box `526..951` (exact) with its top row at the field's bottom edge `y=193`;
day box `x=1255 w=136` → `1255..1391` (exact); the `/pipeline` owner filter `x=1275 w=132` → exact; the same select
with the rule removed (`ua-auto`) gives 70 px, which is what proves the floor is the rule and not the UA.
`appearance: base-select` is ignored below Chromium 123, so an old WebView simply keeps the system list.
`anchor-name` changes no layout on the element itself, so the tuned filter-bar baseline (§1.1) is untouched.

**The phone permissions-matrix overflow («از کادر بیرون زده ادامه اون جدول», `/settings` → دسترسی‌ها).** Measured
at a 414 px viewport before the fix: `.table-wrap` was 325 px with `overflow-x: visible` (the mobile block cleared
it at `max-width: 833px`), the `<table>` inside it was **408 px** and painted to x=445, and
`document.documentElement.scrollWidth` was **445** — the page scrolled sideways and the card border stopped being
the frame. Columns were اجازه 138 · کارشناس فروش 101 · مدیر فروش 82 · مدیر سیستم 88, i.e. the nowrap headers plus
16 px cell padding made the table wider than its card. Only two things use `.table-wrap`: `DataGrid` renders
`table table--cards` (card-ified on phones, so `thead` is hidden and nothing overflows) and this matrix is
`class="table"` — the one table that stays a table on a phone. Fix in `orbit-ui.css`: the wrap owns the scroll
again (`overflow-x: auto`), and for non-card tables the headers wrap with `padding-inline: var(--sp-2)` so the
matrix fits without scrolling. After: table 325 = wrap 325, header row 58 px (two lines), columns 154/64/50/56,
`scrollWidth` **398**. The same card-escape probe run over `/settings` (all five tabs) and `/leads /customers
/deals /calls /tasks /reports /team /activities /telefonchy /pipeline` reports **0 escaping elements** and
`scrollWidth == viewport` everywhere.

Staged by `builds/stage-apk.ps1 -Since <publish-start> -Ver 1.0-14`, which refuses a package older than the build,
reads the manifest back with `aapt2 dump badging` and throws if it disagrees with `-Ver`, and rewrites
`builds/android/SHA256SUMS.txt` from what it actually copied. `builds/android/mapping-1.0-1.txt`
(2026-12-07 03:28) belongs to the **last R8 build** and no longer matches anything here — the current package has
no obfuscation, so it needs no mapping; the file is kept only so the crashing build can still be read.

Measured proof that R8 was the difference (same code, same `Orbit.Ui` assets —
`assets/wwwroot/_content/Orbit.Ui/css/orbit-ui.css` is byte-identical at 53,587 B / `c780f58d…` in both):

| | R8 build (crashes) | no-R8 build |
|---|---|---|
| signed APK | 34,435,705 B `9a657df3…` | 37,556,781 B `0d6ad15b…` |
| dex | 1 file, 5,480,212 B | 2 files, 8,481,896 + 6,543,372 B |
| `mapping.txt` | 12,091,677 B, 22 `R8$$REMOVED$$CLASS$$N` | not produced at all |
| `androidx/core/content/ContextKt` in dex | **absent** | present |
| `androidx/lifecycle/ViewModelProviderGetKt` | **absent** | present |
| `androidx/savedstate/SavedStateKt`, `kotlinx/coroutines/internal/SynchronizedKt` | **absent** | present |

This package carries the Telefonchy screen and the interface fixes before it (icons centered in their box, the
Persian `team` label, the collapsed `.grid-2`/`.grid-kpi` spacing, the mobile drawer close button), plus the two
2026-12-07 changes: the `https://orbit.admetrix.ir` connection default (§1.1 above) and the short drawer label
for `/calls` — «پیگیری» instead of «تماس‌ها و پیگیری‌ها», which is what `SideNav` renders when
`OrbitLayout` opens it as the phone drawer (`Short="true"`); the desktop sidebar still carries the full name, and
the `/calls` page title is unchanged because that names the screen, not the menu entry. The 2026-12-07 12:40 tree
also closes two classes of UI defect the user photographed, in `Orbit.Ui` (so all three hosts get them): the
«مدیر مستقیم» picker on `/team` used to fall back to `TeamMemberDto.ToString()` and rendered the whole record —
email, phone, colour — as the option label and as the DOM `value`, and it now passes `MemberKey`/`MemberText`
while `SelectField` itself refuses any record that has no `TextField` (`(بدون برچسب)` plus a positional key) and
`StatusBadge` refuses any value that is not an enum. Separately, placeholders that read as pre-filled values
(`name@example.com`, `https://`, `#5546DE`, `#2E90FA`, the Telefonchy base URL, and the real owner name in the
call-link picker) are Persian cues now, with the `#` colour format moved into the field `Hint`. The CSS inside it
is the current `src/Orbit.Ui/wwwroot/css/orbit-ui.css`, verified byte-for-byte. Anything added to that file
afterwards is web-only until the next publish.

The `1.0-7` / `1.0.7` tree (2026-12-08 01:42) carries the same two fixes as the `1.0-6` / `1.0.6` run before it —
the app code did not change between those builds, only the Linux packaging and launch scripts (§1.0.1) — and those
two classes were the last open *display* complaints. First, **a component
attribute written without `@` binds the literal attribute text whenever the target `[Parameter]` is typed
`string`/`string?`** — `Value="_form.FullName"` therefore *displayed* `_form.FullName` in the input (the RTL bidi
reorder made it read as `form.FullName_`), which is what the user photographed on the `/leads` «سرنخ جدید» modal
and on `/customers`. Enum, `int`, `decimal` and DTO parameters evaluate the same bare form normally, which is why
half of every modal looked correct and the defect survived review. 180 attributes across 17 pages were swept to an
explicit `@` (`builds/.scratch/fix-bare-value*.ps1`, sources backed up under `builds/.scratch/backup-value-sweep/`);
post-sweep greps show no bare dotted or `_field` expression attribute left, and `TValue="TeamMemberDto"`-style
type parameters stay bare on purpose. Second, the phone task list: `DataGrid` now wraps each cell in
`.cell-body` and the `max-width: 833px` block lays a card row out as label + stacked value (no
`justify-content: space-between`), so nothing is clipped at the screen edge. Measured in the running app inside a
360 px viewport with the library CSS actually loaded: `table display:block`, every visible `td display:flex`
inside `[44..331]`, `documentElement.scrollWidth = 345`, سررسید date and its «عقب‌افتاده» badge on separate lines
beside the label. The `وضعیت` / `مسئول` / `ارتباط` columns stay `hideOnMobile` by design — the card title cell
already carries the «انجام» checkbox and the muted «انجام شده …» line, so status is not lost.

`1.0-8` / `1.0.8` fixes «خطوط فروش هیچی باز نمیشه، همینی روی لودینگ میمونه». The console line the user pasted —
`Error: There was an unhandled exception on the current circuit, so this circuit will be terminated` 273 ms after
the WebSocket connected — is not a caught failure: `Pipeline.razor` renders its KPIs *before* the empty check, and
`AverageProbability` called LINQ `Average()` on `_board.Columns.Where(IsOpen).SelectMany(Deals)`. On an empty board
that throws `InvalidOperationException (Sequence contains no elements)` **inside the render**, so the circuit dies
mid-frame and the browser keeps the last painted frames: five `.skeleton` blocks, no error panel, no retry button,
nothing in the UI to explain itself. Production hit it because a freshly migrated database has no open
opportunities; the local demo seed has 15, which is why it never reproduced until the query was filtered to zero
rows. Fixed with `Select(...).DefaultIfEmpty(0).Average()` (`src/Orbit.Ui/Pages/Pipeline.razor:254`). Reproduced
and re-verified in the running app on the dev host: before the fix, typing a nonsense search freezes the page at
`skeletons=5, cols=0` with exactly that console error; after it, the same filter renders
`cols=8, cards=0, kpi=[۰, ۰ ریال, ۰ ریال, ۰٪]` plus the «کارتی در این فیلتر نیست» state panel and «نمایش همه»,
and clearing the filter returns 15 cards — with zero console errors. `Average()` is the only LINQ aggregate of this
shape in `Orbit.Ui` (`FunnelChart.razor:42` and `ReportService.cs:246/463` already guard `Count == 0`), so no other
page carries the same trap. Note the general rule this teaches: **a computed property evaluated in Razor markup
throws into the circuit, not into the page's `try/catch`** — anything that can touch an empty sequence belongs
inside `LoadAsync`, or must be empty-safe.

`aapt2 dump badging` on `orbit-1.0-8-arm64-release.apk`: package `ir.admetrix.orbit`, `versionCode 8`,
`versionName 1.0`, `minSdkVersion 24`, `targetSdkVersion 36`, `native-code arm64-v8a`, label `اوربیت` — so an
arm64 phone on Android 7.0 or newer installs it, and a 32-bit-only device will not. `apksigner verify` reports
a v3 signer with certificate `CN=Milad Xandi, OU=Software, O=Xandi Interactives` / SHA-256
`058a624b…`, the same keystore as every earlier package.

To tell the two builds apart on the phone, check the size or run
`adb logcat -b crash -d` — the crash line of the R8 build carries no managed inner exception; if the new build
fails for any reason it logs the full chain under tag `OrbitStartup`
(`adb logcat -s OrbitStartup:E`).

**The built-in default is the published server, `https://orbit.admetrix.ir`** — the nginx vhost proxies `/api` to
the API process and every client path in `Orbit.ApiClient` already starts with `api/`, so the base URL is the bare
origin with no port and no suffix (measured: `GET https://orbit.admetrix.ir/api/auth/me` → 401 from Kestrel, not
404 from the edge). Until 2026-12-07 the default was `http://10.0.2.2:5080` on Android and
`http://localhost:5080` elsewhere — a developer-machine address shipped to real phones, which is the
`Software caused connection abort (10.0.2.2:5080)` the user reported. `DeviceSettings.DropLegacyDefault()` rewrites
that saved value on the next launch, because a phone that already saved it would otherwise keep failing.

The app asks for the API address on its own first screen (`/device`), so any host the phone can reach works:
over USB, `adb reverse tcp:5080 tcp:5080` makes `http://127.0.0.1:5080` on the phone the dev API on this
machine without opening a listener on the network; over Wi-Fi the API has to be started bound to the LAN
(`--urls http://0.0.0.0:5080` plus an inbound firewall rule) and addressed as `http://<lan-ip>:5080`. The
manifest carries `android:usesCleartextTraffic="true"` for exactly this development case — drop it once the
host is https.

**The address is movable while the app runs; no restart, and none is asked for.** The login card of a native
install carries a «سرور پیش‌فرض» switch: left on, it names the server it will dial; turned off, it opens a
«نشانی سرور» field with a «ذخیره و اتصال» button, prefilled with whatever is saved (one server per device, the
last one wins). `/device` is still the very first screen a never-configured install sees and edits the same
setting. Both paths go through `IAppHost.UseServerAsync`, and the reason one assignment there is enough is the
shape of `AddOrbitApiClient`: the options object is a **singleton**, and each `AddHttpClient` configure
delegate closes over that same instance and runs again on every `IHttpClientFactory.CreateClient()` — so
`NativeAppHost` sets `OrbitClientOptions.BaseAddress` and every client built after that moment dials the new
host. The one place that would have silently kept the old address is `OrbitHttpClient.Build`, which is why it
resolves the URL against the options instead of against the pooled `HttpClient`;
`tests/Orbit.Tests/EndpointSwitchTests.cs` holds exactly that, with a pooled client deliberately pointed at a
different host. Switching also wipes the stored token, because a token the previous server issued cannot
verify on this one — the next «ورود» is a plain login rather than a confusing 401.

> The keystore and its passwords sit in the repository (`src/Orbit.Maui/miladxandi.keystore` and the
> `AndroidOrbit*Pass` defaults) because that is how the signing has been run so far. Before this tree is
> shared or hosted anywhere, pass the real values on the command line or in the agent's environment
> (`-p:AndroidOrbitKeyStore=… -p:AndroidOrbitStorePass=…`) and drop both the file and the defaults. The
> **upload keystore is permanent for a Play app** — losing it means losing the listing.

> The managed linker and AOT stay off in Release (`AndroidLinkMode=None`, `PublishTrimmed=false`,
> `RunAOTCompilation=false` — AOT is refused by the toolchain unless trimming is enabled, error `XA1030`), and
> no Java-side shrinker runs either (`AndroidLinkTool` unset, see the R8 note above). A
> Blazor WebView circuit resolves components, parameters and JSON contracts by reflection, and a trimmed
> build only reveals the damage on a phone. Size comes back after a device run proves a trimmed build clean.

> `MainPage` is built in C# instead of `MainPage.xaml` because a XAML `<RootComponent ComponentType="{x:Type
> components:Routes}">` asks the XAML source generator to resolve a type the Razor generator produces. Under
> MAUI `10.0.1` that ordering fails with `MAUIX2000: Cannot resolve type "clr-namespace:…:Routes"`; the code
> side has no such dependency.

> Clear-text traffic is still permitted — `android:usesCleartextTraffic="true"` and `NSAllowsArbitraryLoads`
> in the iOS `Info.plist` — because the setup screen accepts a LAN address. Drop both before publishing; each
> store asks why the exception exists.

**iOS** — needs Xcode, so it cannot be produced on this Windows machine. It is built by
[`.github/workflows/ios-adhoc.yml`](../.github/workflows/ios-adhoc.yml) on a `macos-26` runner, which signs an
**Ad-Hoc** `.ipa` and packages an OTA install bundle next to it. Locally the same settings are consumable on any Mac:

```bash
dotnet publish src/Orbit.Maui/Orbit.Maui.csproj -f net10.0-ios -c Release -r ios-arm64 \
  -p:BuildIpa=true -p:MtouchLink=None
```

No `-p:TargetFrameworks=…` (plural) here, and none in the workflow either: it is a global property, so it also lands on
`Orbit.Ui`/`Orbit.Domain`/`Orbit.ApiClient`/`Orbit.Application` and breaks their restore with `NETSDK1005` (measured).
`-f net10.0-ios` alone is what selects the target; a multi-target project on a Mac-only box is narrowed by editing
`<TargetFrameworks>` in the local checkout, which is what the runner does.

`Release|net10.0-ios` sets `CodesignKey` to `$(AppleOrbitDistributionIdentity)`
(default `iPhone Distribution: Behzat Sardan (A6DYFKCNMF)`),
`CodesignProvision` to `$(AppleOrbitProvisioningProfile)` (default `anardoni_export`),
`CodesignEntitlements` to `Platforms/iOS/Entitlements.plist` and `BuildIpa=true`; `RuntimeIdentifiers` is
`ios-arm64` and portrait-only. Both `Apple…` properties are overridable the same way the Android ones are
(`-p:AppleOrbitProvisioningProfile=…`). `dotnet msbuild … -p:TargetFramework=net10.0-ios -p:Configuration=Release
`-getProperty:CodesignProvision,CodesignKey,ApplicationId` prints the resolved trio — measured
`com.anardonii.orbit` / the identity above / `anardoni_export`. One trap that pass exposed: the iOS SDK reads the
profile from **`CodesignProvision`** only (`Xamarin.Shared.targets` passes `ProvisioningProfile="$(CodesignProvision)"`
to the signing task), so a property literally named `ProvisioningProfile` in a csproj is silently ignored and mtouch
guesses. Trimming stays off here too, and the way to switch it off is **`MtouchLink=None` on its own** — nothing else.
`Xamarin.Shared.Sdk.Trimming.props:62` turns that into `_LinkMode=None`, line 68 forces `TrimMode=copy` so every
managed dll is copied verbatim, and the `_ComputePublishTrimmed` target in `Xamarin.Shared.Sdk.targets` then defaults
`PublishTrimmed` to `false` *because there is nothing for the trimmer to do* (`_CanSkipTrimmer`), which skips the
trimmer process outright. Two claims this file used to make were wrong and cost two runs: `PublishTrimmed` must **not**
be `true` — the “iOS projects must build with PublishTrimmed=true” error is explicitly waived while `_CanSkipTrimmer`
holds, and the SDK’s own error text says to «Set ‘MtouchLink=None’ instead to disable trimming for all assemblies»;
nor is passing it harmless — the same block rejects *any* explicit `PublishTrimmed` while `PublishAot` is not `true`,
and `PublishTrimmed=true` together with `MtouchLink=None` is the worst of both: `TrimMode=copy` removes zero bytes yet
ILLink still walks the entire graph. That is exactly what killed run 49112172258: `Optimizing assemblies for size` at
12:57:38, `IL stripping assemblies` at 12:58:27, then 57 minutes of silence until the 60-minute job timeout cancelled
it with no IPA. `Release|net10.0-ios` in the csproj and the workflow now leave `PublishTrimmed` unset, `MtouchLink=None`
does the work, the job ceiling is 90 minutes, and the build step asks the installed pack what it resolved
(`-t:_ComputePublishTrimmed -getProperty:PublishTrimmed,…`) so the claim is measurable in the log rather than in prose.

The workflow, in one line per gate: it selects the newest real `Xcode_*.app` and repairs the `MacOSX.sdk` symlink,
installs SDK `10.0.401` and *overwrites `global.json` in its own checkout* (the repository pin is `10.0.301` +
`latestPatch` so the Windows dev box keeps its workload manifests; on the runner that pin matches nothing), installs
the workload set that matches the runner's Xcode (`10.0.401` → Microsoft.iOS 26.5.10318 for Xcode 26.6;
`10.0.401.1` → 27.0.10722 for Xcode 27 — `newest` is what produced the «requires Xcode 27» failures), refuses to
continue when a secret is empty instead of dying on «base64: error decoding», imports the `.p12` and asserts the
keychain really holds the identity named in the csproj, decodes the profile and asserts its
`application-identifier` covers `A6DYFKCNMF.com.anardonii.orbit` (a profile from another app is the usual cause of
«doesn't include a valid App ID»), proves the `.p12` certificate is actually listed in the profile's
`DeveloperCertificates`, reads `get-task-allow` **by value** to classify the profile (Ad-Hoc profiles carry the key too,
with `false` — only `true` means Development), and then publishes with `-p:CodesignProvision=<profile UUID>`.
The `1.0-17` dispatch (2026-12-13) is what measured those checks against the real profile: it reports
`get-task-allow=false -> ad-hoc`, the profile's `DeveloperCertificates` do contain the `.p12` identity and the
wildcard does cover `com.anardonii.orbit`, so the step logs `PROFILE_SIGNABLE=yes` and the profile gate that used
to kill every run is now clean. The same run surfaced the *next* failure, which is not a signing one at all:
`-p:TargetFrameworks=net10.0-ios` on the command line is a **global** MSBuild property, so it also reached
`Orbit.Ui`, `Orbit.Domain`, `Orbit.ApiClient` and `Orbit.Application`, restore wrote their `project.assets.json`
for `net10.0-ios` only, and the inner build then asked for `net10.0` — four `NETSDK1005` errors ten seconds into
`dotnet publish`. The job now limits `<TargetFrameworks>` inside its own checkout instead (the same runner-local
trick it already uses for `global.json`) and no longer passes the property, so the referenced libraries keep
`net10.0`. The dispatch that followed is the furthest the pipeline has ever got, and it settles the signing question:
after `Orbit.Ui -> …dll` the SDK printed `Detected signing identity:` with `Code Signing Key: "iPhone Distribution:
Behzat Sardan (A6DYFKCNMF)"`, `Provisioning Profile: "anardoni_export" (a4615cde-181d-4683-8cfd-83d7aae23e95) -
25 entitlements`, `Bundle Id: com.anardonii.orbit` and `App Id: A6DYFKCNMF.com.anardonii.orbit`. Certificate, profile
and bundle id therefore already agree — no Apple-side object is blocking an Ad-Hoc build; what was left was purely a
build-time cost, and it is the trimming described above.

Nothing is trusted from the csproj afterwards: the job unzips the produced `.ipa` and reads
`Payload/*.app/Info.plist`, so the **bundle identifier that ships** is compared with the workflow's own
`env.BUNDLE_ID` (`com.anardonii.orbit`; the Android package `ir.admetrix.orbit` is deliberately different), and
`CFBundleVersion` / `CFBundleShortVersionString` /
`CFBundleDisplayName` are taken from the built app rather than guessed. Artefacts are named for that pair, so the
iOS file sits next to the Android one: `Orbit-iOS-1.0-17-<kind>.ipa`, where `<kind>` is the profile type the job
measured (`ad-hoc`, `app-store`, `enterprise` or `development` — so the artefact name itself says whether OTA install
will work) (verified pattern: the extraction commands
against the current csproj return display `1.0`, build `17` — `<ApplicationVersion>17</ApplicationVersion>`, stamped
by `build-android.ps1 -Ver 1.0-17`). `codesign --verify --deep --strict` runs on the
bundle before anything is uploaded. Because the job reads the version out of the checkout, an iOS cut can only be
built from a commit that is already on `main`: the last run recorded in this file still carried build `14`, so
`1.0-15` … `1.0-17` have Android and desktop packages on disk and no `.ipa` yet — each one needs its own
`workflow_dispatch`.

OTA serving is the part that lives outside the runner. The second artefact is a zip containing `ios/` with
`Orbit.ipa` (fixed name, so old links keep working), `manifest.plist`, `index.html`, `orbit-logo.svg` and the
Vazirmatn variable font; the job rewrites `bundle-version` in the manifest (from the built `CFBundleVersion`) and
the `data-base` / `data-version` / `data-build` attributes of the page, then lints the plist and re-reads both
values to prove the rewrite happened. Extract it under the HTTPS root of the same host (§nginx below) and open the
page in **Safari** — `itms-services://` never opens from an in-app browser.

```nginx
location /ios/ {
  types { application/octet-stream .ipa; text/xml .plist; }
  client_max_body_size 200m;
}
```

What *can* be checked on Windows is the C#: `Platforms/iOS/{Program.cs,AppDelegate.cs,IosThemeSync.cs}` and
`MainPage.cs` were compiled with the SDK's Roslyn against `Microsoft.iOS.Ref.net10.0_27.0` and the
`net10.0-ios26.0` MAUI assemblies, with `/nullable:enable /warnaserror+:nullable` — clean. That pass is what
caught two binding mistakes worth knowing about: `UIWindowScene` has **no** `OverrideUserInterfaceStyle` (the
trait is set on each `UIWindow` of the scene, which `IosThemeSync` does), and `NSUserDefaults.ObjectForKey`
is not reachable from managed code, so the stored palette is read and written with `StringForKey`/`SetString`
as `dark`/`light`. Also note MAUI 10 moved `MauiApp`/`MauiAppBuilder` into the `Microsoft.Maui.Hosting`
namespace (implicit usings cover it in a real build). No `.ipa` has been linked, code-signed or run from this
machine; the first device proof is the runner's, then the phone's.

Outstanding, on the Apple developer account rather than in the repository (state after Actions runs #1 and #2,
2026-12-09):

1. The iPhone signing account **is `A6DYFKCNMF`**, not the Admetrix team: run #2 imported the uploaded `.p12`
   (3227 bytes decoded) and `security find-identity -v -p codesigning` returned exactly one identity,
   `iPhone Distribution: Behzat Sardan (A6DYFKCNMF)` (`9DFDEDDACB2EF4A2D16D0EA5811B3C4574AF5B7D`). The csproj,
   `Entitlements.plist` and `env.TEAM_ID` were moved to that team together, so the certificate side is finished —
   the earlier `Apple Distribution: Mohammad sadegh jafar Momeni pour (8JWK38Z6S3)`
   (`3DEB8478368008CCFB6AD1DC12D994565A71C29B`) belongs to the Admetrix account and is no longer requested. The
   secret itself is that team's `.p12`, exported from Keychain → **My Certificates** so the private key rides along.
2. The profile now wired into `IOS_PROVISIONING_PROFILE_BASE64` is **`anardoni_export`**
   (`UUID a4615cde-181d-4683-8cfd-83d7aae23e95`, `TeamIdentifier A6DYFKCNMF`, `application-identifier
   A6DYFKCNMF.com.anardonii.*`) — measured from the run that failed on 2026-12-13. That wildcard is the reason the
   iPhone bundle id moved from `anardoni.export.orbit` to **`com.anardonii.orbit`**: a wildcard App ID only covers
   bundle ids that share its prefix, so no profile of this team could ever sign `anardoni.export.orbit`. All five
   places that carry the identity were changed together (`<ApplicationId>` in the csproj, `Platforms/iOS/Info.plist`,
   `Platforms/iOS/Entitlements.plist`, `ipa-serve/manifest.plist`, `env.BUNDLE_ID`) plus `AppleOrbitProvisioningProfile`,
   whose default is now the real profile name `anardoni_export`.
   The same run also exposed two bugs in the workflow itself, both fixed: it judged the profile type from the **presence**
   of `get-task-allow`, which Ad-Hoc and App Store profiles also carry (with `false`) — it now extracts the value; and
   its App-ID coverage test was a shell *glob*, so `"$TEAM_ID.*"` accepted any wildcard of the team, including one for a
   different app — it now compares the wildcard prefix against `BUNDLE_ID` and additionally checks that the `.p12`
   certificate's SHA‑1 appears in the profile's `DeveloperCertificates`. A profile whose `get-task-allow` is `true`
   (Development) is no longer fatal: the job warns, keeps the `Orbit-iOS-…-development.ipa` name, and still uploads, so
   there is always an artefact — but it must go onto the phone through Xcode or Apple Configurator, not `itms-services`.
   The follow-up dispatch (run 49112172258, same day) then **disproved the “the account owes a new profile” note that
   used to sit here**: nothing on the Apple side is missing. `anardoni_export` is a genuine Ad-Hoc profile — the SDK
   itself accepted it at signing time (`get-task-allow=false`, 2 registered devices, `DeveloperCertificates` contains
   the `.p12` identity, `App Id: A6DYFKCNMF.com.anardonii.orbit`, 25 entitlements). The only thing still to confirm
   from Apple is that *your* test iPhone’s UDID is one of those two devices; if it is not, add it in the developer
   portal and regenerate the same profile. The older profile run #1 was fed (`WildAd`, `UUID 6816c544-afda-4a71-915e-112ddc3323b5`,
   `8JWK38Z6S3.*`, 2 devices) stays refused: wrong team and expired **2026-07-31**.
3. Three repository secrets, in **Settings → Secrets and variables → Actions → New repository secret** (not the
   *Variables* tab, and not in another repo): `IOS_CERTIFICATE_BASE64`, `IOS_CERTIFICATE_PASSWORD`,
   `IOS_PROVISIONING_PROFILE_BASE64` — **done**, with `IOS_CERTIFICATE_BASE64` since replaced by the `A6DYFKCNMF`
   `.p12` that run #2 read (run #1 logged lengths 4536 / 8 / 16396 and passed the precheck).
   `builds/ios-secret-clip.ps1` puts a file's single-line base64 on the clipboard; `builds/ios-p12-inspect.ps1`
   answers which `.p12` holds a given password, whether its private key is inside, and which team issued it.
4. The repository and trigger — **done**: the tree is pushed to `github.com/miladxandi/orbit-crm` (branch `main`)
   with the workflow inside it, and a manual run reaches the build step in about 40 s.
5. The store-facing loosening before any App Store submission: the clear-text exceptions above (§1.1 note) have to
   go, and the untrimmed `MtouchLink=None` build needs a real device run before linking is switched on (an App Store
   build wants `MtouchLink=SdkOnly`, or `Full` with AOT — and `PublishTrimmed` still stays unset so the pack derives it).

### 1.2 Brand mark and icons

`design/orbit-logo/Orbit-Curved.svg` is the source of truth. It carries the artwork twice over: a base64
raster of itself and, underneath, the vector plate path and the vector glyph path. Only the vectors are
used — the raster and the soft drop shadow baked into it are dropped, because Resizetizer renders the
adaptive layers through Skia, which ignores SVG filters, and an icon has to read the same in every mask.

| Format | Where it lives | What it is |
|---|---|---|
| In-app mark (sidebar, login, `/device`) | `src/Orbit.Ui/wwwroot/img/orbit-logo.svg` | the Curved artwork verbatim: rounded plate, `#5B4EE6 → #221D47`, glyph where the export puts it |
| Browser tab + PWA | `src/Orbit.Web/wwwroot/icons/*.png`, `manifest.webmanifest` | 16/32/180/192/512 rasters of the **full-bleed square** plate — launchers and iOS add the radius, so a pre-rounded tile would double it |
| Android adaptive | `Resources/AppIcon/appicon.svg` (background) + `appiconfg.svg` (foreground) | the gradient square and the white glyph, both at the Curved proportions; the glyph measures 42.3% × 50.3% of the 108dp canvas, inside the 61% safe zone |
| Android legacy + round | generated by Resizetizer into `res/mipmap-*/` | composited plate, and the circular crop for `roundIcon` |
| Splash | `Resources/Splash/splash.svg` on `MauiSplashScreen Color="#5546DE"` | the mark alone, centred at 80% of the drawn box |
| Windows | generated into the `win-x64` output | `appicon.ico` plus the tile/unplated scales |

The layers are regenerated from the export by `design/orbit-logo/make-icons.mjs`; nothing in the build
reads the CorelDRAW files directly.

Checked from *inside* the shipped packages rather than from disk, because Resizetizer and AAPT2 both
re-encode: the xxhdpi foreground in the APK and in the AAB measures 42.3% × 50.3% of the canvas at
center 0.494/0.497 against the 512px reference artwork (42.8% × 50.4% at 0.494/0.499), the background
gradient reads `(91,78,229) → (34,29,72)`, the splash draws a white mark centred at 0.497/0.500 on
`#5546DE`, and the Windows `appiconLogo.altform-unplated_targetsize-256.png` and `appicon.ico` land on the
same 43% × 50%. The 1,509-byte `orbit-logo.svg` is what all three hosts actually serve: the web host over
HTTP as `image/svg+xml`, and the hybrid app out of `assets/wwwroot/_content/Orbit.Ui/img/` together with its
`.br`/`.gz` siblings.

### 1.3 Installed web app (PWA)

`Orbit.Web` is the installable build; the hybrid shell is already an installed app and deliberately ships
none of this. What makes it a PWA lives in five places:

| File | Role |
|---|---|
| `src/Orbit.Web/wwwroot/manifest.webmanifest` | name, RTL/`fa`, `display: standalone`, `theme_color`, and `icon-512.png` declared twice — once `any`, once `maskable` |
| `src/Orbit.Web/wwwroot/sw.js` | the shell cache (see the policy below) |
| `src/Orbit.Web/wwwroot/offline.html` | what a launch without a network actually paints |
| `src/Orbit.Web/wwwroot/js/orbit-pwa.js` | registers `/sw.js` after `load`, holds `beforeinstallprompt`, and exposes `orbitPwa.state()` |
| `src/Orbit.Ui/Components/PwaInstall.razor` | the card on `/profile`; reaches the host through the null-safe `orbitUi.pwa` facade |

The maskable claim is real, not copied from a checklist: `orbit-logo-square.svg` fills its canvas with the
gradient plate and keeps the glyph between 43% and 71% of the width, so a launcher that crops to a circle or
a squircle still shows the whole mark.

**Caching policy.** Orbit is a Blazor Server app — the rows come from a live circuit, so nothing here
pretends to be an offline database. Navigations and same-origin assets are **network-first** with the cache
as the fallback (`fetch(req, { cache: 'no-cache' })`), and only three prefixes are cache-first because their
content cannot change under the same name: the Vazirmatn faces, the vendored ApexCharts files, and
`/icons/`. `/_blazor` and `/api/` are never intercepted, and any other origin — the Open API in a split
deployment — passes straight through. The precache list is explicit in `SHELL`; rename it
(`orbit-shell-vN`) when the shell itself changes, since a byte-different `sw.js` already triggers an update on
its own.

Verified on `http://localhost:5180` with the tab at 347×570:

- the worker registers and controls the page (`active = /sw.js`, `waiting = false`), cache `orbit-shell-v3`
  holds `/offline.html`, `orbit-ui.css` and the font at `200`;
- stopping `Orbit.Web` and opening `/leads` renders the offline page from cache — RTL, the Persian copy, the
  logo and the Vazirmatn face all from the cache, `theme-color` following the dark palette, no Blazor script;
- «تلاش دوباره» returns to the live page once the host is back (`/leads`, 10 rows, still worker-controlled);
- editing `orbit-ui.css` and fetching it through the worker serves the new bytes and refreshes the cache
  entry, so a deploy cannot be hidden behind a stale stylesheet;
- `/manifest.webmanifest` is served as `application/manifest+json` by the default static-file provider — no
  content-type mapping had to be added.

`beforeinstallprompt` is what the install card waits on, and a browser only fires it after its own engagement
heuristic, so the card shows the manual route («Install app» in the browser menu, Share → Add to Home Screen
on iOS) until then instead of a button that would do nothing.

**Proxy headers.** Because no asset URL carries a fingerprint, `sw.js`, the manifest and the CSS/JS bundles
must stay revalidating. In the `crm.example.com` block, replace the blanket `immutable` location with:

```nginx
location = /sw.js                              { proxy_pass http://orbit_web; add_header Cache-Control "no-cache"; }
location = /manifest.webmanifest               { proxy_pass http://orbit_web; add_header Cache-Control "no-cache"; }
location ~* ^/_content/Orbit.Ui/(css|js)/      { proxy_pass http://orbit_web; add_header Cache-Control "no-cache"; }
location ~* ^/_content/Orbit.Ui/(fonts|libs)/  { proxy_pass http://orbit_web; add_header Cache-Control "public, max-age=31536000, immutable"; }
```

### 1.4 Windows desktop build and installer

`Orbit.Maui` builds the desktop app as an **unpackaged** WinUI process (`WindowsPackageType = None`), so there
is no MSIX and no store: the artifact is a folder of DLLs plus `Orbit.Maui.exe`, and shipping it is a packaging
problem this repository now solves with Inno Setup.

```powershell
pwsh -File builds\windows\make-installer.ps1                       # one command: newest version -> setup.exe
pwsh -File builds\windows\make-installer.ps1 -Version 1.1.0 -Zip -Capture
```

That single command is the supported route and it fails loudly instead of shipping the wrong bytes: it picks the
version (see below), writes the identity into the csproj, publishes, checks the tree really is self-contained
(`coreclr.dll`, `hostfxr.dll`, `System.Private.CoreLib.dll`) **and** that `Orbit.Maui.exe` already reports the new
`FileVersion`, regenerates the artwork, compiles, then re-reads the produced exe and prints size + sha256. The
stages are separate scripts, so any one of them can be run alone:

```powershell
pwsh -File builds\windows\build-win.ps1            # publish + mirror into builds\windows\app
pwsh -File builds\windows\make-wizard-image.ps1    # branded wizard artwork from the app icon
& 'C:\Users\istock\AppData\Local\Programs\Inno Setup 6\ISCC.exe' /DMyAppVersion=1.0.4 builds\windows\orbit-setup.iss
pwsh -File builds\zip-windows.ps1 -Version 1.0.4   # the portable zip, same tree
```

**Version selection.** `make-installer.ps1` reads the newest `orbit-*-win-x64-setup.exe` on disk and the
`<Version>` in the csproj. If the csproj is already ahead of anything packaged, that pending number is used —
which is why re-running after a failed compile does not silently skip to `1.0.4`; otherwise the packaged number
is bumped (`-Bump patch|minor|major`). `-Version` overrides both.

**Artwork.** `make-wizard-image.ps1` draws both images the .iss embeds from `app\appiconLargeTile.scale-400.png`
— the shipped brand plate at 1240x1240, so the installer logo is the shortcut logo, not a redraw of it:

- `wizard-sidebar.png` 720x1380 (the 164:314 area Inno keeps, at ~4x so it stays sharp): the plate gradient from
  `orbit-logo.svg` (`#5B4EE6 → #3A318F → #221D47`), the plate itself clipped to the SVG's 21.87 % corner radius,
  three tilted orbit rings with moons, two radial glows, a seeded starfield, the `ORBIT` / `CRM` wordmark in
  Segoe UI Semibold and Light with hand-set tracking, the Persian category line, then version and site.
- `wizard-small.png` 512x512 — the brand plate alone, on transparency, shown on every page. Inno's modern wizard
  does **not** preserve the aspect of this file: it stretches it into a fixed square box (measured by compiling a
  throwaway installer whose small image was a solid 2.5:1 magenta rectangle — it rendered as exactly 77x77 px at
  150 % DPI; the probe is `builds\windows\.scratch\headertest\measure.ps1`, rerunnable with `-ProbeW/-ProbeH`). A
  plate + wordmark lockup therefore arrives crushed and illegible, which is why the header carries only the plate.
  The wordmark belongs to the sidebar art and to the page title.

The starfield is seeded (`System.Random(20261207)`) on purpose: art that changes bytes on every run makes the
installer's sha256 meaningless. The Persian line is built from code points because a shell-written literal
arrives as `??????`, and GDI+ shapes it correctly with `StringFormatFlags::DirectionRightToLeft` — verified by
rendering «اوربیت» and looking at the pixels. Code points are also the reason that line has to be **looked at**
after every edit: a transposed pair shipped «مدیریت اربیطات با مشتری» on the 1.0.3 installer, which reads as
nonsense to a Persian speaker and no diff review catches it. `WizardSizePercent=110` is the only size change; the
6.7.3 compiler here has no `ScrollBox` directive, so the wizard must fit without one.

It is proof, not decoration — `builds\windows\capture-setup.ps1` launches the compiled setup, finds the real
wizard window (Inno's first phase has no window; the caption is what identifies the child, not the process name)
and `PrintWindow`s it: `shot-setup-<version>.png`, or `-Capture` from `make-installer.ps1`.

**Memory.** The compiler needs headroom: with 0.9 GB of physical RAM free the first `lzma2/max` attempt died
mid-compression at 13 MB written, and the same settings only finished on a quiet machine. `make-installer.ps1`
therefore refuses to start under 2.0 GB free unless `-Fast` switches it to `lzma2/fast`.

**The build has to be self-contained, and until 2026-12-07 it was not.** Measured in the previous
`builds\windows\app` (771 files, 168 MB): no `coreclr.dll`, no `hostfxr.dll`, no `System.Private.CoreLib.dll` —
a framework-dependent tree. It runs on a machine that has the .NET 10 Desktop Runtime and does nothing
anywhere else; the exe exits before a window exists and the Application log stays empty (`Application Error`
and `Windows Error Reporting` event counts were 0 over six hours of testing), which is exactly what "ویندوز
باز نمیشه" looks like from the outside. So the Android diagnosis did **not** transfer: `AndroidLinkTool`/R8 is
a Java-side shrinker that the Windows target never runs.

`build-win.ps1` publishes `-r win-x64 --self-contained true -p:UseMonoRuntime=false`. The last property is not
cosmetic: the .NET 10 MAUI default asks for `Microsoft.NETCore.App.Runtime.Mono.win-x64` 10.0.10 and the feed
reachable from this machine has no 10.x of that package (`NU1102: Found 125 version(s) in nuget.org [Nearest
version: 9.0.0-preview.7…]`), while the CoreCLR packs for 10.0.10 are already in `E:\NugetPackages`
(`NUGET_PACKAGES` points there). Current tree: 666 files / 251,821,676 B with `coreclr.dll`, `hostfxr.dll` and
`System.Private.CoreLib.dll` inside, so the target PC needs no .NET at all. The Windows App SDK is already
self-contained in the output (`Microsoft.WindowsAppRuntime.dll`, `Microsoft.ui.xaml.dll`, `resources.pri`), so
no Windows App Runtime redist either.

**WebView2 is still an external dependency** — the app renders through it and the runtime is not part of the
publish output. `orbit-setup.iss` reads the three EdgeUpdate keys Microsoft documents
(`HKLM64 …\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}\pv`, the same key under `WOW6432Node`, and
the `HKCU` copy) and only then runs the bootstrapper with `/silent /install`. On this machine the value lives
under `WOW6432Node` (`pv=158.0.4370.61`), which is why all three paths are read. The bundled file is the
**Evergreen bootstrapper**, 1,846,536 B, `sha256 10fd2720374297d03886c70bb3ef26dcdf985d55b30ef885da05233037fa0375`,
Authenticode `CN=Microsoft Corporation`, from `https://go.microsoft.com/fwlink/p/?LinkId=2124703` — *not*
`linkid=2124701`, which redirects to the 294,666,976 B standalone installer.

**The WebView2 profile must not sit next to the exe.** An unpackaged app gets `<exe>.WebView2` in its own
directory by default (it existed in `builds\windows\app` before this change), and `Program Files` is not
writable by a standard user, so WebView2 fails with `Unable to create user data folder, Access Denied.`
`MauiProgram.CreateMauiApp` now sets `WEBVIEW2_USER_DATA_FOLDER` to `%LOCALAPPDATA%\Orbit\WebView2` for the
Windows target only. Verified by running the installed build: `%LOCALAPPDATA%\Orbit\WebView2\EBWebView`
appears and nothing is created next to the exe.

Version identity: `ApplicationDisplayVersion`/`ApplicationVersion` (1.0 / 7) are the store values and feed the
Android manifest — `builds/android/build-android.ps1 -Ver 1.0-<code>` now stamps `<ApplicationVersion>` itself,
because staging only renames files and a `orbit-1.0-5.apk` carrying `versionCode 4` was a real output once;
`builds/stage-apk.ps1` reads the manifest back with `aapt2 dump badging` and throws when the name lies. The
desktop build is identified by its own version resource, set in the Windows-scoped `PropertyGroup` of the project
and stamped by `make-installer.ps1`. `1.0.3` was the first build that points at `https://orbit.admetrix.ir` by
default — `1.0.2` shipped the `localhost:5080`/`10.0.2.2:5080` fallback, so it is the one to stop handing out.
`1.0.4` changes no app code: it exists because the `1.0.3` wizard art shipped two branding defects (a crushed
header mark and «اربیطات»), and an installer already installed on a customer PC is replaced by a higher version,
not by a same-version file with different bytes. `1.0.5` is the first installer whose pages render a square header
mark *and* carry the `/team` fixes in §1.1 (the manager dropdown no longer prints a `TeamMemberDto`, and the
example-looking placeholders are Persian cues). Programs and Features shows `Orbit CRM 1.0.5` from the installer,
not from the exe. `1.0.6` carries the `@`-binding fix described in §1.1 (every value in the `/leads` and
`/customers` modals binds the real field instead of printing the attribute text) and the phone task-card layout.
`1.0.7` is the same app code re-published clean — `dotnet clean Orbit.sln -c Release` plus both `builds/linux`
output directories deleted first — so no earlier intermediate object file can be inside any of the three
artefacts; nothing functional changed since `1.0.6`, and a PC that already has `1.0.6` does not need this one.
`1.0.8` carries the `/pipeline` empty-board crash fix (below), and a desktop install does need it: `/pipeline`
freezes on the skeleton there exactly as it does in the browser.
`1.0.9` carries the `.input-affix` fix from §1.1 (the unit chip «ریال»/«دقیقه» no longer wraps outside the field)
and the rest of the current source. The MCP server is **not** usable from it: `/api/mcp` lives in `Orbit.Api`, and
the desktop app is a client of the hosted API (§1.0.1).
`1.0.11` carries the phone permissions-matrix fix too — the same stylesheet, so a narrow desktop window (under the
833 px breakpoint) gets it as well. Verified the same way as Android: `builds/windows/app/wwwroot/_content/Orbit.Ui/css/orbit-ui.css`
is byte-identical to the source (61,130 B), the tree asserts `exe=1.0.11.0`, and the log carries both
`ISCC-EXIT=0` and the literal `Successful compile`.

`1.0.14` is the desktop twin of Android `1.0-14`: the dropdown anchor rule (§1.1) and the API-key modal that would
not close, on top of the `1.0.13` set (the «سرور: … / تغییر نشانی» row on the hybrid login screen, the
`CallAnalysis` card on a call and on the customer card, the «وب‌هوک‌ها» and «کلیدهای API» tabs and the «دریافت نرخ»
button in `/settings`, and the live rate table). Verified the same way as
Android — `builds/windows/app/wwwroot/_content/Orbit.Ui/css/orbit-ui.css` is byte-identical to the source
(67,750 B, sha256 `ca2e7f02…`), the tree asserts `exe=1.0.14.0` with `tree=667 files 252,166,601 B`, and
`builds/windows/installer-174843.log` carries `VERSION=1.0.14 (was 1.0.14 in csproj, newest packaged 1.0.14;
explicit -Version)`, the literal `Successful compile`, `ISCC-EXIT=0` and
`SETUP=orbit-1.0.14-win-x64-setup.exe size=66146090 sha256=9fba4e0a…`. The `CS-IDENTITY=written 1.0.14` line is in
the *earlier* 17:06 log: `make-installer.ps1` only prints it when it rewrites the version in the script, and this run
found it already stamped, so the identity proof here is `exe=1.0.14.0` + the `SETUP=` row. A desktop install still
talks to the hosted API, so the webhook dispatcher, the OS event record and
`/api/mcp` run where `Orbit.Api` runs, not inside this installer.

`1.0.17` is the desktop twin of Android `1.0-17` and of the §1.0.1 server cut: the dashboard funnel card is the only
behavioural difference from `1.0.16`, and the setup proves it the same way — the literal is in
`src/Orbit.Maui/bin/Release/net10.0-windows10.0.19041.0/win-x64/publish/Orbit.Ui.dll` (3,842,048 B, 15:19:20) while
the installer was wrapped at 15:21:01. Measured 2026-12-13: `builds/windows/latest-win.log` carries `START=15:18:10`,
`PUBLISH-EXIT=0`, `ROBOCOPY-EXIT=1`, `bytes=299,004,703`, `END=15:19:43`; the chain log carries
`compile … /DMyAppVersion=1.0.17` and `WARNING setup.exe FileVersion=1.0.17` — Inno re-reading the built binary, which
is how this file checks the number instead of trusting the `.iss`. The packaged stylesheet under `builds/windows/app`
is 70,286 B `f72a6fe6…a303b1a4`, the same hash as the APK entry and the loose file in the linux bundle. The previous
cut shipped setup 80,841,369 B at 11:09 and zip 116,676,399 B, so `1.0.17` grew by 12 KB and 4 KB —
which is what a Razor-only change costs, against the 14.7 MB jump recorded for `1.0.15` below.

`1.0.15` is the desktop twin of Android `1.0-15` and of the server cut in §1.0.1 — demo mode, the sms.ir/Resend
messaging channels, the MCP registration guard. Measured 2026-12-13: `builds\windows\latest-win.log` carries
`START=09:04:10`, `PUBLISH-EXIT=0`, `ROBOCOPY-EXIT=3` (a mirror that copied files, under the 8 threshold),
`bytes=298885318`, `END=09:08:05`; the packaged app is `Orbit.Maui.exe` 292,352 B with `FileVersion=1.0.15.0`,
`ProductVersion=1.0+33ff42b2…`. The installer log `installer-090409.log` ends
`SETUP=orbit-1.0.15-win-x64-setup.exe size=80812427 sha256=a94700d3…a926` and `ZIP=DONE`. Stylesheet proof:
`builds/windows/app/wwwroot/_content/Orbit.Ui/css/orbit-ui.css` is 69,566 B, sha256 `c64ebf27…a23d`,
`identical_to_source=True` — the same hash as the APK entry and the loose file in the linux bundle, and its `.gz`
(18,265 B) and `.br` (15,521 B) siblings came along too.
**The setup is 14.7 MB larger than `1.0.14`'s 66,146,090 B and the zip 19.3 MB larger than its 97,334,861 B.**
The tree being compressed grew from 252,166,601 B (667 files) to 298,885,318 B, so this is extra payload in the
publish output — *what* accounts for the ~46 MB is not established here, and it should not be handed out as
"the new features made it bigger" until someone diffs the two file lists.
The three things that do prove the build are the ones above: `exe=1.0.15.0`, the `SETUP=` row, and the css hash.
The runtime band this installer ships is **10.0.15**, not the server's 10.0.16, and that is documented in §1.1
(«Which .NET runtime the clients ship»): `MicrosoftNETCoreAppRuntimePackageVersion` was tried here, exited 0, and
changed nothing.

```
builds/windows/orbit-1.0.17-win-x64-setup.exe  # 80,853,663 B — sha256 74a81b9578051ed2e6627b5e3ec46b1cad898dafb1d5e3fae83ea5dfc6c2c4c7
builds/windows/orbit-1.0.17-win-x64.zip        # 116,680,538 B — sha256 4e762eb355241f8a677e6457ff98561f339eb829b4aa536b5cabc2ab2a5596da
builds/windows/orbit-1.0.16-win-x64-setup.exe  # 80,841,369 B — sha256 8cc7f38c6f198c1d4c3878e9bcdf3e4d793c991918d7ff91b4e0802912a3ebd2
builds/windows/orbit-1.0.16-win-x64.zip        # 116,676,399 B — sha256 9055b89217378fd4eed19265a13513ea5272e49f63b3ab07eaacea158a679bc7
builds/windows/orbit-1.0.15-win-x64-setup.exe  # 80,812,427 B — sha256 a94700d30a0c0e74aa076abc0846ceeda27faa0b18fea88bd87f82248aa8a926
builds/windows/orbit-1.0.15-win-x64.zip        # 116,620,175 B — sha256 e6a087301ebb0b37a2e7faa693017ede5561c1d7569f487c8c4b914f94bc71ea
builds/windows/orbit-1.0.14-win-x64-setup.exe  # 66,146,090 B — sha256 9fba4e0a180e569fb160bce451c0e41168cf0883d87232e85d69afd88dc46202
builds/windows/orbit-1.0.14-win-x64.zip        # 97,334,861 B — sha256 730e9f28123e99cb3f4b756a75be21b40af81f16b2d2ef33ef7316ed05cdaae5
builds/windows/orbit-1.0.13-win-x64-setup.exe  # 66,137,789 B — sha256 6d4607db4dcc598ad678a2b0a35ea9aa40aeb2035c568c93cad63c31d904af29
builds/windows/orbit-1.0.13-win-x64.zip        # 97,330,584 B — sha256 b05b4943c04f0708ea4a1c26905d084ab922b4523bf9de3331eca521b9700711
builds/windows/orbit-1.0.12-win-x64-setup.exe  # 66,136,473 B — sha256 0de497ee557bc4d1e668c76e264f4e17d05b1a3c0ad76706ba38d9058a082ad0
builds/windows/orbit-1.0.12-win-x64.zip        # 97,328,866 B — sha256 7a46ad8056a76bc34d2ac6e25fa378114f0b03be46a80c48e722983ea3f5b555
builds/windows/orbit-1.0.11-win-x64-setup.exe  # 66,033,242 B — sha256 295f46a0d321c83d3e44b5547b01afb699c46631182f3ffbafebb7070ab81f83
builds/windows/orbit-1.0.11-win-x64.zip        # 97,192,196 B — sha256 61a0e84074ce9ffb7c1075e666cbedf6d904b42fd5718a5b60e643e54551994a
builds/windows/orbit-1.0.9-win-x64-setup.exe   # 66,030,570 B — sha256 260c86f9cad860ac457de9dc263c41f75e82d52cf89768a35e09c23bb9ccdfd4
builds/windows/orbit-1.0.9-win-x64.zip         # 97,191,535 B — sha256 05a3843ee62490a6e9b7f41458ddbf8565085a37afba87a77810669584342bc3
builds/windows/orbit-1.0.8-win-x64-setup.exe   # 66,035,386 B — sha256 100d231dddb579713127cd2c576c7130b1ef1ab0232afba0c3ddffd92096bf59
builds/windows/orbit-1.0.8-win-x64.zip         # 97,187,180 B — sha256 e846f65a9e086375fd882414501045c2e925c70775417b52df3a58b0b7dba7ea
```

Both `1.0.4` and `1.0.5` were compiled with `lzma2/max` on a quiet machine (2.5–4.7 GB free); the `1.0.3` file is
12.8 MB larger because that compiler was killed mid-compression at 1.0 GB free RAM and had to fall back to
`lzma2/fast`.

The zip is the same tree for people who refuse an installer (no admin, portable copy).
`builds/windows/orbit-1.0-win-x64.zip` (2026-12-06, 51,505,095 B) is the **framework-dependent** tree described
above — it still sits there for comparison and must not be sent to anyone: on a PC without the .NET 10 Desktop
Runtime it does exactly nothing.

`AppId` in the .iss is a fixed GUID (`{5256C3BB-…}`) and must never be regenerated, or an upgrade installs a
second copy next to the first. `PrivilegesRequiredOverridesAllowed=dialog commandline` gives the usual choice
between "for me" (`%LOCALAPPDATA%\Programs\Orbit`) and "for everyone" (`C:\Program Files\Orbit`, elevated), and
`/CURRENTUSER` or `/ALLUSERS` on the command line picks it without asking.

The installer was verified by actually running it, not by reading the script:
`/CURRENTUSER /VERYSILENT` exited 0, registered `Orbit CRM 1.0.2 | Admetrix` at
`%LOCALAPPDATA%\Programs\Orbit` (668 files / 256 MB), created the Start Menu and desktop shortcuts, logged
`WebView2 runtime already installed: 158.0.4370.61` and skipped the bootstrapper, and the launched app stayed
alive and painted the RTL dashboard. **Not yet exercised: the elevated all-users path**, which needs a UAC
prompt — the only difference is the install directory, and the profile folder no longer lives there.

The installer is **unsigned**, so SmartScreen shows "Windows protected your PC" on the first run
(«More info → Run»). Signing needs an OVSE code-signing certificate and a timestamp authority; nothing in the
build pipeline does it today.

> A zip or an exe that arrives through Telegram or a browser carries `Zone.Identifier`, and the extracted
> `Orbit.Maui.exe` is then blocked before it starts. Check with
> `Get-Item .\Orbit.Maui.exe -Stream *` (a clean file lists only `:$DATA`) and unblock with
> `Unblock-File`. The locally built tree was measured clean. The portable zip has the same rule as before: the
> exe only works inside the full folder, next to its DLLs and `wwwroot`.

## 2. From `.env.example` to the real environment

Nothing in `src/` loads a `.env` file, so the file is documentation plus the mechanism your host
happens to provide:

| Host | How the variables arrive |
|---|---|
| systemd | `EnvironmentFile=/etc/orbit/orbit.env` in the unit (see §5) |
| Docker Compose | `deploy/.env`, read automatically for interpolation (see §6) |
| IIS / App Pool | Application Host Environment, or `sc.exe config … obj=` + registry `Environment` value for a service (see §4) |
| Interactive smoke test | `set`/`$env:` or `export` before `dotnet …/Orbit.Api.dll` |

Minimum set that must differ from development:

```ini
ASPNETCORE_ENVIRONMENT=Production
ASPNETCORE_URLS=http://127.0.0.1:5080
ConnectionStrings__Orbit=server=127.0.0.1;port=3306;database=orbit_crm;uid=orbit;pwd=…;charset=utf8mb4;
Orbit__Auth__SigningKey=<openssl rand -hex 32>
Orbit__Database__SeedDemoData=false
Orbit__Storage__Attachments=/var/lib/orbit/attachments
# only for the web host:
Orbit__ApiClient__BaseUrl=http://127.0.0.1:5080
```

- The key is not optional: `TokenService` throws at startup when `Orbit__Auth__SigningKey` is missing
  or shorter than 32 bytes, so the API will not boot at all.
- `appsettings.json` ships `ConnectionStrings:Orbit` with `uid=root;pwd=CHANGE_ME` and
  `Orbit:Cors:Origins` = `http://localhost:5100`, `https://localhost:5101`. Those defaults are not
  deployment values; override them.
- `src/Orbit.Api/appsettings.Development.json` is git-ignored and must never reach a server.
- Both `appsettings.json` files ship an `Orbit:Sentry:Dsn` (§5, "Error reporting"). It is a write-only key, so
  leaving it alone still reports somewhere useful; set it when reports must land in a project of their own, or
  empty to stop reporting.
- `IS_DEMO` must not be set at all (§6.1). It is the only variable in the file whose accidental presence
  silently turns a working workspace into a showroom where nothing saves.

## 3. Database schema and seeding

**What actually exists in the repo** (verified):

- `src/Orbit.Infrastructure/Data/Migrations/` contains `20261206045225_InitialCreate`,
  `20261206144128_TelefonchyIntegration`, `20261208074306_TelefonchyAutoAnalysis` and
  `20261208082057_ApiKeys`, plus `OrbitDbContextModelSnapshot.cs`. So production schema = **EF
  migrations**, not `EnsureCreated`. `MigrateOnStartup=true` applies the missing ones at boot; the two
  newest add the `TelefonchySettings.AutoAnalysis` column and the `ApiKeys` table and touch no existing
  data.
- At boot, `Program.cs` runs (only when `Orbit:Database:MigrateOnStartup` is true)
  `DbBootstrap.MigrateAsync` → `db.Database.MigrateAsync()` with 5 attempts and back-off, so the API
  tolerates MySQL still warming up inside a Compose stack.
- The `Orbit:Database:SeedOnStartup` block is nested *inside* the migrate block: if
  `MigrateOnStartup=false`, seeding never runs regardless of `SeedOnStartup`.
- `DbSeeder.RunAsync` exits immediately when `db.Users` is non-empty
  ("بذرگذاری رد شد…"), so it is safe on every boot and cannot rewrite a live database. To re-seed you
  must delete the users first (or point at an empty schema). That guard is a read-then-write with no lock,
  so it is safe **one process at a time**: two nodes that both boot against an unseeded schema crash the
  loser (§3.1).
- Baseline (always seeded): one `WorkspaceSettings` row (`فضای کاری اوربیت`, `Asia/Tehran`,
  default currency `IRR`, week start Saturday, monthly revenue target 8,000,000,000 IRR, reminders 15
  minutes before), 6 currencies, 8 pipeline stages, 8 lead sources, 6 team logins.
- Demo dataset (only when `SeedDemoData=true`, the default in `appsettings.json`): accounts, contacts,
  relationships, leads, opportunities, buying committees, calls, tasks, notes, reminders and a back-dated
  activity timeline. On top of that catalogue it seeds four scenario threads — an SMS/e-mail campaign with
  its delivery reports, a phone-system day with its raw webhook traffic, the outbound webhook queue with
  three API keys, and the access rules plus the exchange-rate history behind them — so every screen a
  visitor opens has a story in it rather than an empty table.
  **Set `Orbit__Database__SeedDemoData=false` for a real workspace**, and note that `IS_DEMO=on` turns it on
  by itself (§6.1): a showroom with empty screens shows nothing.
- Demo mode (`IS_DEMO=on`, or `Orbit__Demo__Enabled=true`) is a different thing from demo data and is
  documented in §6.1. It has to be **absent** from a production environment; a value that is not one of
  `on`/`1`/`true`/`yes`/`y`/`da`/`بله` counts as off, so a typo cannot disable a real deployment's writes.
- The seeded password for all six logins is the development constant `Orbit@2026`. Force a change
  before opening the system: `POST /api/auth/change-password`, or delete the accounts and create them
  through `POST /api/team`.
- The automated tests are the one place `EnsureCreatedAsync` is used
  (`tests/Orbit.Tests/CrmHarness.cs`) — it builds the schema straight from the model. That means a
  model change is green in tests even if you forgot to add a migration; generate one before deploying.

Adding a migration (developer machine; the repo has **no** `dotnet-ef` tool manifest, so the tool must
be installed separately — this step was not executed as part of documenting the repository):

```bash
dotnet tool install -g dotnet-ef
dotnet ef migrations add <Name> --project src/Orbit.Infrastructure --startup-project src/Orbit.Api
```

MySQL specifics worth carrying into the runbook:

- Character set `utf8mb4` everywhere (the connection string sets it; the database should be created
  with `CHARACTER SET utf8mb4`).
- `AddDbContext` uses `UseMySQL(...)` with `EnableRetryOnFailure(3)`; a transient MySQL restart is
  retried per command, on top of the 5 boot attempts.
- The database may be MariaDB, but the migrations lock is not provider-neutral: `MySql.EntityFrameworkCore`
  runs `SELECT GET_LOCK('__EFMigrationsLock',-1)` and casts the answer to `long`, and MariaDB returns `NULL`
  for a negative timeout (warning 1411). That aborts boot with
  `InvalidCastException: Unable to cast object of type 'System.DBNull' to type 'System.Int64'`.
  `MariaDbMySqlHistoryRepository` (registered with `ReplaceService<IHistoryRepository, ...>`, and in
  `OrbitDbContextFactory` for `dotnet ef database update`) issues the same lock with a 60 second timeout.
- Unique indexes cover soft-deleted rows as well (see `TeamService.EnsureUniqueAsync`, which has to
  call `IgnoreQueryFilters` to see them), so re-using a deleted user name or email is rejected by
  design.
- Money is stored in decimal columns and converted to the workspace default currency in memory, so the
  seeded `ToDefaultRate` values must be corrected under **Settings** after a baseline seed — they are
  explicitly placeholders, not market data.

### 3.1 Running the same build as several nodes

Answered by measurement on 2026-12-13 rather than by reading the code, because every claim below has a side
effect that a reader would otherwise have to trust. Setup: one `dotnet build src/Orbit.Api -c Release -o
builds/.scratch/scalebin` output (`Orbit.Api.dll` 310,272 B) run as **three and four concurrent processes from
that same directory**, ports 5361–5365, one MySQL 9.0.1 on `127.0.0.1:3306`, schemas `orbit_crm_scale` and
`orbit_crm_scale2`, a loopback webhook receiver answering 202 after 4 s. Both schemas and every process were
removed afterwards; nothing here depends on them surviving.

**Booting the same binaries concurrently works.** Three `dotnet Orbit.Api.dll` processes from one folder
listened at once, each with `Content root path` pointing at the shared directory. `Orbit.Web` is the cheap
half: it holds no queue and no writer, so N copies behind a round-robin proxy is the normal way to scale it.
The token lives in the browser and the render mode is `InteractiveServerRenderMode(prerender: false)`, so a
circuit is per-node state, not correctness state — sticky sessions are a UX preference (a dropped circuit
reconnects and re-reads), not an auth requirement.

**The API half duplicates side effects unless the workers are switched off, measured:**

- *Webhook queue*: 8 leads queued 8 `WebhookDeliveries` rows. The receiver took **16 POSTs for 8 delivery
  ids — every row exactly twice**, the two copies 0.77–0.80 s apart, and each of the two node logs reported
  one dispatch pass that sent something. `WebhookDispatch.RunOnceAsync` selects due rows with no
  `FOR UPDATE`, no claim and no status flip before the POST; the batch is saved only after all 25 rows are
  walked (`WebhookDispatch.cs` L38-61). Every POST carries `X-Orbit-Delivery`, so a receiver *can* dedupe —
  but only if it chooses to.
- **The queue does not admit it happened.** After the run, all 8 rows read `status: Sent, attempts: 1`. The
  operator-facing «گزارش ارسال‌ها» therefore shows a clean single-delivery history for traffic the customer
  received twice. Nobody will find this by looking at the delivery log.
- *API-key revocation*: a key resolved on both nodes, then `DELETE /api/settings/api-keys/{id}` through node
  A. Node A answered **401** on the next request, node B answered **200**; node B answered 401 only after
  150 s. `ApiKeyAuthenticator.Invalidate` is a `IMemoryCache.Remove` in the process that served the delete,
  and `ResolveWindow` is 60 s. `docs/API.md` («takes effect on the next request») is true per instance, not
  per cluster. Revoking a leaked key on a two-node API does not stop it for up to a minute.
- *Rate budget*: with a fresh key, node A returned **429 on request #121** (`Orbit:RateLimit:ApiKeyPermitPerMinute`
  = 120), the very next request with the same key to node B returned **200**, and node A stayed at 429. The
  fixed window is in-process, so the enforced ceiling is `N × permit` — the desk budget becomes 600 × N.

**Two nodes booting at the same time against an unseeded schema kills one of them.** Nodes C and D were
started together on `orbit_crm_scale2` (empty) with `MigrateOnStartup=true`. The migration lock behaved as
documented: D logged `No migrations were applied. The database is already up to date.` and never re-applied a
migration — so §3's `MariaDbMySqlHistoryRepository` fix is proven under contention, on MySQL 9.0.1. Then D
died before Kestrel bound: `MySqlException: Duplicate entry 'AED' for key 'currencies.PRIMARY'` inside
`DbSeeder.RunAsync`, surfacing as an unhandled `DbUpdateException` (process exit `-532462766` = `0xE0434352`).
The `db.Users.AnyAsync()` guard is a read-then-write with no lock. A fourth node with migrate **and** seed
left on, started against an already-seeded schema, came up normally — so this is specifically *concurrent
first boot*, not seeding in general. `MigrateOnStartup=false` on replicas removes the exposure entirely, and
that is already the documented production setting.

**The five hosted services and the switch for each** (all default `true`, all read per process):

| Worker | Gate |
|---|---|
| `WebhookDispatchWorker` | `Orbit:Integrations:Webhooks:Enabled` |
| `MessageDispatchWorker` | `Orbit:Integrations:Messaging:Enabled` |
| `SmsStatusWorker` | `Orbit:Integrations:Messaging:StatusPoll` |
| `TelefonchySyncWorker` | `Orbit:Integrations:Telefonchy:AutoSync` |
| `FxRateWorker` | `Orbit:Integrations:Fx:Enabled` |

`IS_DEMO=on` registers none of them (`Program.cs` L32-47), which is why a demo box is already safe to run
several copies of.

**Topology that follows from the numbers:** N × `Orbit.Web` + exactly one `Orbit.Api` with the five workers
on + as many extra `Orbit.Api` nodes as needed with **all five gates false**. Extra gates worth knowing about
on a multi-node box: `Orbit:Storage:Attachments` is a local path (`App_Data/attachments`, else
`<AppContext.BaseDirectory>/storage/attachments`), so nodes on different machines need shared storage or
uploads stop being readable; `MoneyConverter` (2 min) and the webhook endpoint snapshot are per-process
caches, so a settings change appears on each node on its own schedule.

**Not measured, deliberately left out:** whether two copies of the *linux single-file* bundle
(`builds/linux/api/Orbit.Api`, 59,990,412 B, one file plus 6 sidecars) can boot from the same executable at
the same time. That is a .NET host extraction question, it needs a Linux box, and the runs above used a
loose-output build. Do not quote a number for it until someone boots the shipped bundle twice.

## 4. Windows

Either host runs as a console app (`dotnet Orbit.Api.dll`), and the usual way to keep it alive is the
built-in Windows service host:

```bat
sc create OrbitApi binPath= "C:\orbit\api\Orbit.Api.dll" start= auto DisplayName= "Orbit CRM API"
sc description OrbitApi "Orbit CRM Web API (Kestrel)"
```

A `.dll` binPath is not directly executable, so in practice you either publish self-contained (giving
`Orbit.Api.exe`) or run the framework-dependent exe:

```bat
sc create OrbitApi binPath= "C:\orbit\api\Orbit.Api.exe" start= auto obj= ".\OrbitService" password= "********"
```

Environment variables for a service do not come from the interactive session; the standard place is
the service's `Environment` registry value (REG_MULTI_SZ, `NAME=VALUE` lines), applied as:

```bat
reg add "HKLM\SYSTEM\CurrentControlSet\Services\OrbitApi\Environment" /v Path /t REG_MULTI_SZ ^
  /d "ASPNETCORE_URLS=http://127.0.0.1:5080\0ASPNETCORE_ENVIRONMENT=Production\0ConnectionStrings__Orbit=server=127.0.0.1;port=3306;database=orbit_crm;uid=orbit;pwd=…;charset=utf8mb4;"
```

(There is no `Microsoft.Extensions.Hosting.WindowsServices` package reference in the repo, so no
`UseWindowsService()` call exists — the service simply runs the exe and logs to stdout/console. Route
that output with `sc`/NSSM or a scheduled task if you need file logs.)

**IIS + ARR reverse proxy** (keeps Kestrel off 443 and gives one certificate):

1. Install IIS + Application Request Routing, enable **ARR → Proxy** (URL Rewrite is not required for
   the API, but ARR proxying is).
2. Reserve the ports in `http.sys` so IIS can bind 80/443 while Kestrel holds 5080/5180:

   ```bat
   netsh http add urlacl url=http://+:5080/ user=.\OrbitService
   netsh http add urlacl url=http://+:5180/ user=.\OrbitService
   ```

3. Sites: `api.example.com → http://localhost:5080` and `crm.example.com → http://localhost:5180`,
   with "Disable proxy buffering" (or `webSocketEnabled="true"` at the site level) so the Blazor Server
   circuit's WebSocket (`_blazor`) is not buffered or dropped.
4. Because TLS terminates at IIS, add the forwarded-headers handling you want before the app builds
   absolute URLs; nothing in the current `Program.cs` calls `UseForwardedHeaders`, and neither host
   calls `UseHttpsRedirection` (the web host only adds `UseHsts` outside Development).

## 5. Linux: systemd + nginx

Reference unit files — the repo contains no service files, so copy and adjust paths:

```ini
# /etc/systemd/system/orbit-api.service
[Unit]
Description=Orbit CRM API
After=network-online.target mysql.service
Wants=network-online.target

[Service]
Type=notify
User=orbit
Group=orbit
WorkingDirectory=/var/lib/orbit/api
# single-file bundle (§1.0.1): the runtime is inside the binary, no /usr/bin/dotnet needed
ExecStart=/var/lib/orbit/api/Orbit.Api
# framework-dependent publish instead: ExecStart=/usr/bin/dotnet /var/lib/orbit/api/Orbit.Api.dll
EnvironmentFile=/etc/orbit/orbit.env
Environment=ASPNETCORE_URLS=http://127.0.0.1:5080
RuntimeDirectory=orbit
Restart=always
RestartSec=5
UMask=0027
NoNewPrivileges=true
ProtectSystem=full
ProtectHome=true
ReadWritePaths=/var/lib/orbit/attachments

[Install]
WantedBy=multi-user.target
```

```ini
# /etc/systemd/system/orbit-web.service  (identical shape, different paths and port)
#   WorkingDirectory=/var/lib/orbit/web
#   ExecStart=/var/lib/orbit/web/Orbit.Web
#   Environment=ASPNETCORE_URLS=http://127.0.0.1:5180
# The listen address belongs in the unit, not in the shared EnvironmentFile: both services read the
# same /etc/orbit/orbit.env, and each needs a different ASPNETCORE_URLS.
# Environment: Orbit__ApiClient__BaseUrl=http://127.0.0.1:5080 (in orbit.env)
```

Deploying the bundles: `rsync`/`scp` the two `builds/linux/*` folders to `/var/lib/orbit/{api,web}`,
`chmod +x Orbit.Api Orbit.Web`, and `chmod 600 /etc/orbit/orbit.env` (it holds the signing key).

```bash
systemctl daemon-reload && systemctl enable --now orbit-api orbit-web
journalctl -u orbit-api -f      # migration + seeding lines appear here
curl -s http://127.0.0.1:5080/health
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:5080/swagger/v1/swagger.json   # 200
```

### 5.1 supervisord instead of systemd

`builds/linux/orbit.supervisor.conf` and `builds/linux/orbit.supervisor.env.example` are the same two
processes expressed for supervisord. Four things differ from the systemd shape, and each is a real trap:

1. **supervisor has no `EnvironmentFile`, and neither `env <file>` nor `source` is a substitute.** Both
   programs therefore run a launcher (`api/start.sh`, `web/start.sh`, shipped as
   `aapanel/start-api.sh` / `aapanel/start-web.sh`) that reads the file **literally**: split at the
   first `=`, strip one layer of surrounding quotes the way systemd does, `export` valid names, and collect
   names bash cannot hold to hand to `env 'NAME=value' ./Orbit.Api` at exec time. With a plain
   `set -a; . orbit.env` on a systemd-style (unquoted) file, the two failures are measured, not theoretical:
   - `ConnectionStrings__Orbit=server=127.0.0.1;port=3306;database=orbit_crm;uid=…;pwd=…` ends at the first
     `;`. The app gets `server=127.0.0.1`, and the process dies during migration with
     `ArgumentNullException: Value cannot be null. (Parameter 'Database')` after
     `Database is not ready yet (attempt 4/5)`. `uid`, `pwd`, `database`, `port` and `charset` leak into the
     environment as five unrelated variables and the shell still returns 0.
   - `Logging__LogLevel__Microsoft.AspNetCore=Warning` is not a valid bash name (the dot), so bash parses the
     whole word as a command: `command not found`, rc 127, value never set. It is the only kind of key that
     has to go through `env`, and the launcher does that automatically for any name with a character outside
     `[A-Za-z0-9_]`.
   If you prefer the quoted form instead, `orbit.supervisor.env.example` is bash-safe
   (single quotes, no `export`, no dotted key) — the two styles are not interchangeable.
1.5. **`command=env $SITE/orbit.env ./Orbit.Web` is not "load this env file" — it is "exec this file".**
   GNU `env` consumes `NAME=value` arguments and then treats the next word as the program; orbit.env is mode
   640, so the kernel answers `env: '/www/wwwroot/orbit.admetrix.ir/orbit.env': Permission denied` once per
   `autorestart`, the process never starts, and `supervisorctl status` still just says BACKOFF. There is no
   env-file option in `env` at all (`-s` is unknown to it) — that is what systemd's `EnvironmentFile=` does,
   which is why the same line looks fine in the §5 unit and fails here.
1.6. **A quoted file is still not safe to `source` if it has CRLF endings.** Editing `orbit.env` in a Windows
   editor (the panel's own 文件 editor saves what you paste) puts a `\r` at the end of every line. Under
   `set -a; . orbit.env` that produces two symptoms, both measured against a reproduced copy:
   - every blank line becomes a command word: `orbit.env: line 7: $'\r': command not found` (lines 7, 10, 17,
     20, 25, 30, 35 and 40 in a file with eight comment blocks) — noisy, and still rc 0 overall;
   - every quoted value keeps its `\r` *inside* the string, so the app receives `charset=utf8mb4;\r`. The
     single quotes protect the `;` and nothing else.
   The launchers strip the `\r` before splitting, so they work on a CRLF file; if you insist on `source`,
   normalize first and prove it: `sed -n '/\r$/p' $SITE/orbit.env | wc -l` must print 0.
2. **`Logging__LogLevel__Microsoft.AspNetCore` cannot be exported this way.** A variable name containing a
   dot is not a valid bash name; sourcing died with `command not found` (rc 127) when it was in the file.
   That category is already `Warning` in the `appsettings.json` next to each binary. Verified: sourcing the
   shipped sample now exports all 16 keys with rc 0.
3. **`HOME` must point somewhere writable.** The bundles are `PublishSingleFile` +
   `EnableCompressionInSingleFile`, so the managed assemblies unpack into `$HOME/.net/<app>/<hash>/` on
   first start; without a writable HOME the process dies before Kestrel binds the port. `directory=` is the
   other half: it is the content root from which `wwwroot/`, `appsettings.json` and
   `Orbit.Web.staticwebassets.endpoints.json` are resolved.

4. **The app lives inside the nginx document root, and so does `orbit.env`.** The deploy target is
   `/www/wwwroot/orbit.admetrix.ir`, which in AAPanel is the directory the panel's server block was created
   to serve, and the env file sits in it next to `api/` and `web/`. File permissions do not help against a
   root-run nginx master, so `aapanel/orbit.nginx-block.conf` closes it at the nginx layer — **written with
   `location =` and `location ^~`, not with regex**, because the panel vhost is
   `location ^~ / { proxy_pass …1322 }` + `location ^~ /api { …1323 }`: when the longest matching prefix
   location carries `^~`, nginx stops there and never evaluates regex locations, so a
   `location ~ /\.env` deny in that server block is dead code. Exact `=` matches and longer `^~` prefixes
   still win. Today nothing is actually exposed (every request is proxied, and neither content root contains
   `orbit.env`), so this file is insurance for the day the site is switched back to static/PHP — install it
   and prove it from outside. Moving the env to `/etc/orbit/orbit.env` (`root:www 640`) is the
   belt-and-braces version and needs only the two launcher paths edited (`ORBIT_ENV_FILE`).

The shipped files use that BT layout: `user=www` (the owner of every `/www/wwwroot` tree, so no chown war
with the panel), `directory=/www/wwwroot/orbit.admetrix.ir/{api,web}`, `HOME=/www/orbit.home`. A non-panel
host usually wants `user=orbit` and `/var/lib/orbit` instead — those three lines are the only difference.

5. **Ports are a three-way agreement, and only one of the three is inside this repository.**
   `location ^~ /api { proxy_pass http://127.0.0.1:1323; }` → the API profile's `ASPNETCORE_URLS`;
   `location ^~ / { proxy_pass http://127.0.0.1:1322; }` → the web profile's; and `Orbit__ApiClient__BaseUrl`
   in `orbit.env` → what `Orbit.Web` uses to reach the API over loopback, so it must be the API's number
   (1323), never the public one. The two profiles here carry 1323/1322 for exactly that reason; a mismatch is
   silent — supervisor reports RUNNING, nginx answers 502 for the API half and the UI loads but shows empty
   grids. `ORBIT_API_URLS` / `ORBIT_WEB_URLS` in `orbit.env` override the profile if you would rather keep all
   three numbers in one file.

```bash
SITE=/www/wwwroot/orbit.admetrix.ir

# 0. integrity + glibc + ICU, before anything runs
cd $SITE && sha256sum -c SHA256SUMS.txt          # every row must be OK
ldd ./api/Orbit.Api | head -3                    # ELF, not a Windows PE
ldconfig -p | grep -c libicu                      # 0 => apt install libicu72 (or dnf install libicu)

# 1. exec bits — unzip/FTP strips them and the failure is a bare "Permission denied"
chmod +x $SITE/api/Orbit.Api $SITE/web/Orbit.Web

# 2. secrets: this env file is inside the document root, so step 6 is not optional
[ -f $SITE/orbit.env ] || install -m 640 -o root -g www $SITE/aapanel/orbit.env.example $SITE/orbit.env
chown root:www $SITE/orbit.env && chmod 640 $SITE/orbit.env
sed -i 's/\r$//' $SITE/orbit.env                 # CRLF => `$'\r': command not found` and values ending in \r
$EDITOR $SITE/orbit.env                          # real MySQL password + Orbit__Auth__SigningKey
sed -n '/\r$/p' $SITE/orbit.env | wc -l          # 0
grep -c '^Logging__LogLevel__Microsoft' $SITE/orbit.env   # 0 is fine (appsettings already Warning); the
                                               # launchers accept a dotted key anyway, `source` never will

# 3. writable HOME for the single-file extraction cache + both storage folders
mkdir -p /www/orbit.home /www/orbit.home/attachments /www/orbit.home/telefonchy /var/log/orbit
chown -R www:www /www/orbit.home /var/log/orbit $SITE
test -w /www/orbit.home && echo HOME_OK

# 4. one manual boot first: supervisor hides a startup crash behind restart loops
cp $SITE/aapanel/start-api.sh $SITE/api/start.sh && cp $SITE/aapanel/start-web.sh $SITE/web/start.sh
chmod +x $SITE/api/start.sh $SITE/web/start.sh
cd $SITE && sudo -u www bash api/start.sh        # or: bash web/start.sh  (Ctrl-C after the listen line)
# The scripts resolve everything from their own location ($0), so `command=bash api/start.sh` with
# directory=$SITE works exactly like the absolute command in the shipped profiles.

# 5. hand it to supervisor (distro layout; for the panel see the next block)
cp $SITE/orbit.supervisor.conf /etc/supervisor/conf.d/orbit.conf   # RHEL: /etc/supervisord.d/orbit.ini
supervisorctl reread && supervisorctl update && supervisorctl start all
supervisorctl status
```

**AAPanel (BT).** Its Supervisor plugin does not use `/etc/supervisor/conf.d/`: every managed program is one
`.ini` inside the profile folder, so the two programs ship as
`builds/linux/aapanel/orbit-api.ini` and `builds/linux/aapanel/orbit-web.ini` — a single file with two
`[program:…]` sections is how the distro package is configured, and the panel UI would only ever show one of
them. Drop both in and reload:

```bash
P=/www/server/panel/plugin/supervisor
cp $SITE/aapanel/orbit-api.ini $SITE/aapanel/orbit-web.ini $P/profile/
grep -A2 '\[include\]' $P/supervisord.conf                 # must glob profile/*.ini

# the env file is inside the document root, so close it at nginx before anything goes live
cp $SITE/aapanel/orbit.nginx-block.conf /www/server/panel/vhost/nginx/well-known/orbit-block.conf
# add one line inside server{ } of /www/server/panel/vhost/nginx/orbit.admetrix.ir.conf — the panel's
# 配置文件 editor is the reliable way; a blind sed here tends to land outside server{ } and nginx -t fails:
#   include /www/server/panel/vhost/nginx/well-known/orbit-block.conf;
nginx -t && nginx -s reload

supervisorctl -c $P/supervisord.conf reread
supervisorctl -c $P/supervisord.conf update
supervisorctl -c $P/supervisord.conf status
```

`ps -ef | grep supervisord` gives the real `-c` path if `supervisord.conf` is not where this says; use what
the running process reports instead of guessing. Logs go to `$P/log/orbit-api.err.log` (the panel's own log
dir, so they show in its UI) rather than `/var/log/orbit`. Two panel-specific cautions: editing a profile
through the web UI rewrites that `.ini` from form fields, so the `environment=` quoting is worth re-checking
after any UI edit; and do not raise `numprocs` — the second copy of either process fails on the already-bound
port and sits in a restart loop.

`$SITE/orbit.env` is `root:www 640` because supervisord drops to `user=www` before running the command, and
the file holds the signing key — 644 would let any local user read it, and the nginx block above is what
keeps remote readers out. Note that 640 does **not** protect against nginx: the master process runs as root.

```bash
curl -s http://127.0.0.1:1323/health                                        # {"status":"ok"}
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:1323/swagger/v1/swagger.json   # 200
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:1322/login        # 200
tail -n 40 /www/server/panel/plugin/supervisor/log/orbit-api.err.log   # distro path: /var/log/orbit/api.err.log

# the leak probe (run from a machine OUTSIDE the server, not 127.0.0.1)
for p in orbit.env orbit.env.example start-api.sh start-web.sh aapanel/orbit-api.ini \
         api/appsettings.json web/appsettings.json web/Orbit.Web.staticwebassets.endpoints.json; do
  printf '%s %s\n' "$(curl -s -o /dev/null -w '%{http_code}' https://orbit.admetrix.ir/$p)" "$p"
done                                            # every line must be 403/404, never 200
```

nginx as the TLS edge. Both hosts need the WebSocket upgrade for the Blazor circuit:

```nginx
map $http_upgrade $connection_upgrade { default upgrade; '' close; }

upstream orbit_api { server 127.0.0.1:5080; }
upstream orbit_web { server 127.0.0.1:5180; }

server {
  listen 443 ssl http2;
  server_name crm.example.com;
  ssl_certificate     /etc/letsencrypt/live/crm.example.com/fullchain.pem;
  ssl_certificate_key /etc/letsencrypt/live/crm.example.com/privkey.pem;

  location / {
    proxy_pass http://orbit_web;
    proxy_http_version 1.1;
    proxy_set_header Upgrade    $http_upgrade;
    proxy_set_header Connection $connection_upgrade;
    proxy_set_header Host              $host;
    proxy_set_header X-Forwarded-For   $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_read_timeout 100s;   # longer than the default circuit keep-alive interval
  }
}

server {
  listen 443 ssl http2;
  server_name api.example.com;
  # same ssl_* lines
  location / {
    proxy_pass http://orbit_api;
    proxy_set_header Host $host;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    client_max_body_size 26m;  # attachments: 20 MB file limit + multipart overhead
  }
}
```

Two consequences of what is (and is not) in the source:

- Neither `Program.cs` calls `UseForwardedHeaders()`, so the API's login audit IP
  (`AuthService` → `HttpContext.Connection.RemoteIpAddress`) records the proxy address, not the client,
  behind nginx/ARR. Add the middleware if you need real client IPs in `login attempts`/audit rows.
- CORS (`Orbit:Cors:Origins`) is only exercised when a browser calls the API directly. The shipped web
  host calls it from the server, so same-origin deployments do not need an entry — but the current
  `appsettings.json` list does not include the web host's development port `5180` (it lists 5100/5101),
  so any direct-browser client must be added explicitly.

### RTL asset caching

Static assets come from `app.UseStaticFiles()` in `src/Orbit.Web/Program.cs` plus the Razor Class
Library `Orbit.Ui`. The URLs the browser actually requests (from `Components/App.razor`) are:

```
/_content/Orbit.Ui/css/orbit-ui.css
/_content/Orbit.Ui/js/orbit-ui.js
/_content/Orbit.Ui/js/orbit-charts.js
/_content/Orbit.Ui/libs/apexcharts/apexcharts.min.js   (lazy: injected only when a chart renders)
/_content/Orbit.Ui/libs/apexcharts/apexcharts.css
/_content/Orbit.Ui/fonts/vazirmatn-var.woff2      (also + -medium, -bold; preloaded as font)
/Orbit.Ui.styles.css        (scoped CSS bundle)
/Orbit.Web.styles.css
_framework/blazor.web.js
```

The charting library is vendored under `src/Orbit.Ui/wwwroot/libs/apexcharts/` rather than pulled from a CDN:
the MAUI shell has no internet in the field, and 5.0.0 is the last release whose manifest still says MIT —
from 5.1.0 ApexCharts ships its own dual license (paid above a revenue ceiling, and an OEM agreement for a
library shipped inside a product distributed to users). `apexcharts.min.js` is 576,627 B,
`sha256 50897a9bbd8650a69593e1fab9fbe42365b087755c07d0174c0507fcab004b11` — the npm tarball's declared
integrity for 5.0.0; `LICENSE` next to it records what upstream claims.

Interface icons are not an asset request at all: the outline geometry of **Tabler Icons 3.36.0** (MIT) is
copied into `src/Orbit.Ui/Components/Icon.razor` as compile-time strings, so no icon font or CDN is fetched
and the glyphs inherit `currentColor` and the theme. Replacing them means editing that dictionary, not a
build step.

- The page is `lang="fa" dir="rtl"`; the stylesheet is a single RCL file with logical properties, so
  there is no separate RTL stylesheet to cache-bust — one entry is enough.
- **None of these hrefs carries a fingerprint or version query**, and the app sets no cache headers
  itself. The service worker is network-first for exactly that reason, so the proxy must not undo it:
  immutable belongs on the fonts and the vendored charting files only, and the stylesheets, scripts,
  `sw.js` and the manifest have to keep revalidating — see §1.3.

  inside the `crm.example.com` server block above:

  ```nginx
  location ~* ^/_content/Orbit.Ui/(fonts|libs)/ {
    proxy_pass http://orbit_web;
    add_header Cache-Control "public, max-age=31536000, immutable";
  }
  location ~* /(Orbit\.(Ui|Web)\.styles\.css|_framework/|sw\.js|manifest\.webmanifest)$ {
    proxy_pass http://orbit_web;
    add_header Cache-Control "no-cache";               # bundles whose URL never changes
  }
  ```

### MCP server (`/api/mcp`) — ships with the API, nothing else to install

`src/Orbit.Api/Mcp` mounts a Model Context Protocol server inside the API process, so it appears on the next
`Orbit.Api` publish and disappears on rollback. There is **no third process, no new port, no service unit, and
no supervisor program** — the `api/start.sh` launcher and both `.ini` profiles are unchanged.

Why the proxy needs no edit:

- The route is `/api/mcp`, and every vhost here already forwards `/api` to the API process — on the panel
  deployment `location ^~ /api { proxy_pass http://127.0.0.1:1323; }`, under systemd whatever `nginx` sends to
  `:5080`. `location ^~ /api` is longer than `location ^~ /`, so it wins and the request reaches Kestrel.
- The guard block (`builds/linux/aapanel/orbit.nginx-block.conf`) has no exact `location =` for it, so nothing
  returns 404 ahead of the proxy.
- Arvan CDN sits in front of the same `/api` prefix and passes it through today (every screen's REST call goes
  through it). MCP traffic is POST + `text/event-stream`, which a CDN does not cache, and
  `MapOrbitMcp` adds `X-Accel-Buffering: no` and `Cache-Control: no-cache, no-transform` on the route so
  nginx does not buffer the SSE response either.

Turn it off per environment with `Orbit__Mcp__Enabled=false` in `orbit.env` (default `true` in
`src/Orbit.Api/appsettings.json`). The flag is read before the pipeline is built, so `false` removes the
endpoint itself — it is not an authentication layer.

Authentication is the same JWT the web UI uses; there is no separate key, so there is nothing new to keep
secret in the environment. **Since the API-key release a machine client has a second option**: a key issued
in Settings → کلیدهای API (`X-Orbit-Key: orbit_…`) that authenticates as its creator and does not expire
until revoked, so a long-lived MCP client no longer has to refresh a token every 8 hours. Both work on
`/api/mcp`. A client that only sends a header is pointed at the site with the bearer access token
(`docs/API.md` §6 has the request shape and the client JSON, §1.1 the key). Two operational consequences:

- **Token lifetime is the client's problem.** `Orbit__Auth__AccessTokenMinutes` is 480, so a static header
  stops working after 8 hours; mobile-style clients are capped at 60 by `AuthService`. Either the MCP client
  refreshes, or it signs in again, or it uses its own user account whose password you can revoke in
  Settings → Team.
- **WAF / panel rules on `/api` apply to MCP too.** The route accepts JSON bodies with a `method` field
  (`initialize`, `tools/list`, `tools/call`), so anything that rewrites or filters `/api` request bodies can
  break it. If a client reports the connection closing, prove it with the smoke script from outside before
  touching Kestrel:

  ```bash
  curl -s -o /dev/null -w '%{http_code} %{content_type}\n' -X POST https://<host>/api/mcp \
    -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
    -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"probe","version":"1"}}}'
  ```

  `401` is the correct answer with no token (it means the route is mounted and nginx passed it through).
  `404` means the `/api` prefix is not reaching this process; `200` means `RequireAuthorization` is not in
  effect, which is a deployment mistake.

Optional, only if a client streams many events and sees them arrive in one batch:

```nginx
location = /api/mcp {
  proxy_pass http://127.0.0.1:1323;
  proxy_http_version 1.1;
  proxy_buffering off;
  proxy_read_timeout 300s;
}
```

### Outbound webhooks — the queue drains inside the API process

`WebhookDispatchWorker` is a `IHostedService` registered in `Program.cs`, so webhook delivery appears on the next
`Orbit.Api` publish and disappears on rollback. **There is no third process, no new port, no service unit, no
supervisor program and no nginx edit** — delivery is outbound from the API, so nothing on the listening side
changes, and both `api/start.sh` and the `.ini` profiles stay as they are.

What the deploy actually has to carry is two tables, created by the migration that ships in this build
(`20261208090934_Webhooks` → `WebhookEndpoints`, `WebhookDeliveries`; MariaDB on the panel reports them lowercased,
as it does every table here). With `Orbit__Database__MigrateOnStartup='true'` they appear on start; with it off,
run the same `dotnet ef database update` the rest of the schema needs, or every send fails on a missing table.

Runtime shape, all of it read from code rather than configured: a tick every **15 s** after a 15-s startup delay,
**25** due rows per pass, a **5-s** timeout per POST, retries at **1/5/30/120 minutes** and a dead row after **5**
attempts. So a receiver that is briefly down costs delay, never an event, and a stuck endpoint cannot slow the CRM
for anybody — the queue simply grows and the settings screen shows the backlog per address.

The one thing that can genuinely break it is egress: the API process must be able to open an outbound TLS
connection to the receiver. If the panel firewall or the hosting provider blocks outbound 443, deliveries fail with
a connection error and retry forever until they dead-letter. Prove it from the server, not from a laptop:

```bash
curl -s -o /dev/null -w '%{http_code} in %{time_total}s\n' -m 6 -X POST https://<receiver-url>
```

Anything under 5 s that answers is a receiver Orbit will accept. Then use **Settings → وب‌هوک‌ها → تست ارسال**, which
enqueues a `ping` and sends it in the same request, so the response code and the failure text land in the delivery
log immediately — no waiting a tick to learn whether the address works.

Two keys gate the surface in `orbit.env` (the defaults are in code — `WebhookDispatch.Enabled` and `WebhookGuard`,
and `appsettings.json` carries no `Integrations` block at all):

| Key | Effect |
|---|---|
| `Orbit__Integrations__Webhooks__Enabled` | `false` stops the worker at boot. Queued events are **kept** and go out untouched when it is turned back on; the endpoints and their history are unaffected. |
| `Orbit__Integrations__Webhooks__AllowInsecure` | `true` permits `http://` and same-machine targets. Off by default: the URL is operator-supplied, and the same form is an easy way to make the server reach its own internal ports. Turn it on only for a receiver that truly lives on this box. |

Nothing prunes `WebhookDeliveries` yet, so a busy workspace accumulates one row per event per endpoint. If it gets
large, deleting old rows is safe at any time — the queue is write-only bookkeeping, and the CRM record it describes
lives elsewhere:

```sql
DELETE FROM WebhookDeliveries WHERE CreatedAtUtc < UTC_TIMESTAMP() - INTERVAL 90 DAY;
```

The endpoint secret is stored in plaintext in `WebhookEndpoints` because the sender must HMAC with it; it never
leaves the server except in the one-time reveal on the settings screen. Anyone who can read that column can forge
events for that address, which is why the whole tab sits behind `settings.manage`. Rotate from the screen (or
`POST /api/settings/webhooks/{id}/rotate`) if a receiver is decommissioned — the old secret stops working at once.

### Messaging (sms.ir + Resend) — two more workers, three tables, no new listening port

Sending SMS and email appears on the next `Orbit.Api` publish: `MessageDispatchWorker` and `SmsStatusWorker` are
both `IHostedService` registrations in `Program.cs`. As with the outbound webhooks above, **there is no new
process, port, service unit, supervisor program or nginx `location`** — both providers are dialed outbound from
the API, and the single inbound path is an ordinary HTTPS POST to a route `/api/` already covers.

What the deploy has to carry is three tables, created by the migration that ships in this build
(`20261212130903_Messaging` → `MessagingSettings`, `OutboundMessages`, `OutboundMessageEvents`). With
`Orbit__Database__MigrateOnStartup='true'` they appear on start; with it off, run the same
`dotnet ef database update` the rest of the schema needs, or the message tab fails on a missing table.

Credentials are **not** environment variables. The two API keys, the SMS line and the sender address live in
`MessagingSettings` and are typed on **Settings → پیامک** and **Settings → ایمیل**, both behind `settings.manage`.
The columns are plaintext for the same reason the webhook secret above is: the outgoing request is built from
them. No response ever carries them back — a status read returns a fingerprint hint instead, so a leaked
response is not a usable credential.

Runtime shape, all of it read from code rather than configured:

| Movement | Cadence | What one pass does |
|---|---|---|
| `MessageDispatchWorker` → hands queued rows to the provider | 20-s startup delay, tick every **20 s** | **25** due rows, retried at **1/5/30/120 min**, given up after **4** attempts |
| `SmsStatusWorker` → pulls delivery reports back from sms.ir | 45-s startup delay, tick every **60 s** | **40** messages queried by id; anything still unresolved after **7 days** closes as undeliverable |

Neither timer is optional in the way a sync job usually is. **sms.ir exposes no status webhook**, so without the
second worker an SMS card would read «ارسال شد» forever whether or not the handset was ever switched on. Resend
works the other way round and has **no status API to ask**, so an email's state moves *only* when its signed
webhook lands. The whole "delivery status on the contact's card" promise therefore needs egress **and** ingress.

Egress, proved from the server rather than from a laptop:

```bash
curl -s -o /dev/null -w 'sms.ir %{http_code} in %{time_total}s\n' -m 8 https://api.sms.ir/v1/line
curl -s -o /dev/null -w 'resend %{http_code} in %{time_total}s\n' -m 8 https://api.resend.com/emails
```

Both are answered with a 4xx when the key is missing or the method is wrong — that is a **pass**, it means the
provider was reached. A timeout is a blocked outbound 443.

Ingress: Resend posts to `https://<public host>/api/messaging/resend/webhook`. The route is `[AllowAnonymous]` and
trusts a Svix signature instead of a token, so no auth header is involved and nothing in nginx changes. The host
part is resolved in order: the value saved on the email tab, then `Orbit__PublicBaseUrl`, then
`Orbit__Integrations__PublicBaseUrl` — the key Telefonchy's callback is already built from, so a server deployed
once needs no new variable before a webhook can be registered. If none of the three is set the tab still saves and
says why the receiver could not be created.

The receiver itself is created from Orbit (**Settings → ایمیل → ساخت وب‌هوک**), which calls `POST /webhooks` on
Resend and stores the `whsec_…` signing secret that exists only in that one response. A proxy in front of the API
that strips or rewrites `svix-*` headers breaks delivery status *silently* — the route answers 200 to every push
it rejects, on purpose, so prove the path by its body instead of by its status:

```bash
curl -s -m 8 -X POST 'https://<public host>/api/messaging/resend/webhook' -H 'content-type: application/json' -d '{"type":"email.delivered","email_id":"probe"}'
```

`{"accepted":false,"reason":"…امضا…"}` is the correct answer: the headers arrived, and Orbit refused a delivery it
could not verify. Anything claiming `accepted` for a `probe` id is a proxy that ate the signature comparison.
After that, **Settings → پیامک → آزمایش اتصال** and the email tab's equivalent check both credentials against the
provider in one request, and **ساخت وب‌هوک** re-registers (rotating the secret) if the receiver was deleted on the
provider's side.

Two keys gate the timers in `orbit.env` (the defaults are in code; `appsettings.json` carries no messaging block):

| Key | Effect |
|---|---|
| `Orbit__Integrations__Messaging__Enabled` | `false` stops the dispatch worker at boot. Rows stay «در صف ارسال» and go out untouched when it is turned back on. Sending from a card still works — that path submits in the same request. |
| `Orbit__Integrations__Messaging__StatusPoll` | `false` stops the report poll: messages keep their send status and never advance to «تحویل شد». Email is unaffected — its status arrives by webhook regardless of this key. |

History is one `OutboundMessages` row per recipient plus an `OutboundMessageEvents` note per provider report, and
nothing prunes either yet. The card entry a human reads lives in `Activities`, so clearing old traffic is safe once
the events that reference it go first:

```sql
DELETE e FROM OutboundMessageEvents e JOIN OutboundMessages m ON m.Id = e.MessageId
 WHERE m.CreatedAtUtc < UTC_TIMESTAMP() - INTERVAL 365 DAY;
DELETE FROM OutboundMessages WHERE CreatedAtUtc < UTC_TIMESTAMP() - INTERVAL 365 DAY;
```

### The OS event record — a synchroniser reads changes off this box

The same events are also written into the machine's own record (Windows Event Log / the systemd journal / a JSONL
file), one complete JSON object each: the operation, the receiver, the web method, the delivery id, the actor, the
full body and the field-level new values. An outside agent reads changes without ever calling `Orbit.Api` and
without an Orbit credential — and it still sees them when **no webhook endpoint is configured**, which is exactly
what the webhook half cannot promise. Spec and field table:
[API.md § OS event record](file:///D:/Projects/.NET/Orbit/docs/API.md).

Nothing to migrate and nothing to open: no table, no port, no nginx rule, no supervisor program. The writer lives in
the API process (`ISystemEventLog`, built in `OrbitServices.AddOrbitData`), so it appears on the next `Orbit.Api`
publish. Three sinks are fed the same line, and one being unreachable never stops the other two or the user's save:

| Key | Effect |
|---|---|
| `Orbit__Integrations__EventLog__Enabled` | `false` stops the OS record only — the webhook queue, the delivery log and the audit trail are untouched. Default true. |
| `Orbit__Integrations__EventLog__Directory` | where `orbit-events-<yyyy-MM-dd>.jsonl` is written. Set it **outside** the app tree (`/www/orbit.home/events`), because a republish wipes `<app>/logs`. Empty means `<app>/logs`. |
| `Orbit__Integrations__EventLog__RetainDays` | old day-files are deleted once a day past this many (default 14). Disk grows with events/day, not with users; a day of a busy workspace is a few MB. |
| `Orbit__Integrations__EventLog__File` / `__Windows` / `__Journal` | each sink on its own. The file is the guarantee: the journal caps a message at ~64 kB (a `payload` is trimmed to `MaxRecordChars`, 30000, before it gets there) and both OS logs rotate away history. |

Read it from the server, in whichever shape the middleware on that box prefers:

```bash
tail -F /www/orbit.home/events/orbit-events-$(date -u +%F).jsonl   # the dependable one, one JSON object per line
journalctl -t orbit-crm --since -10min -o json                     # the same lines through journald
```

`/www/orbit.home/events` is created on the first write, so there is nothing to pre-make — but it must be writable by
the user the API runs as, and the journal only shows the record when `/dev/log` exists (it does under systemd; a
minimal container has none, and the sink says so once and continues with the file).

Windows self-host: the record lands in the **Application** log under the source `Orbit CRM`
(`Get-WinEvent -FilterHashtable @{LogName='Application'; ProviderName='Orbit CRM'}`), and creating that source needs
elevation. Run this once from an elevated shell when the API is not a service account:

```powershell
New-EventLog -LogName Application -Source 'Orbit CRM'
```

Without it the API logs one warning and every record still lands in the JSONL file, so nothing is lost — the
synchroniser is simply pointed at the file instead of `Get-WinEvent`.

### Live exchange rates — the worker reads the feed from this box

`FxRateWorker` is a `BackgroundService` registered with the API, so like the webhook drainer it adds **no process,
no port, no supervisor program and no nginx rule**. It is off per workspace until somebody turns on
«به‌روزرسانی خودکار نرخ» on Settings → ارز و پول, which is deliberate: a feed that moves the rial rewrites every
revenue total in the workspace, and that is an operator's decision, not a boot default.

The build carries one more migration: `20261208102700_CurrencyRates` → the `CurrencyRates` history table (plus the
index on `CurrencyCode, FetchedAtUtc`) and two columns on `WorkspaceSettings` (`RatesSource`, `RatesAutoRefresh`).
The three this build adds together are `20261208082057_ApiKeys`, `20261208090934_Webhooks`,
`20261208102700_CurrencyRates`; `MigrateOnStartup` applies them in order, and with it off they are the same
`dotnet ef database update` the rest of the schema needs.

| Key | Effect |
|---|---|
| `Orbit__Integrations__Fx__Enabled` | global kill switch for the timer. The manual «دریافت نرخ» button works either way. Default true. |
| `Orbit__Integrations__Fx__RefreshMinutes` | how often the worker passes, floor **5** (below that the free feed is polled harder than it republishes). Default 60. |

The feed itself is **not** in the env file — it is `WorkspaceSettings.RatesSource`, edited on the settings screen:
either `er-api` (open.er-api.com, no key) or any URL containing `{0}` for the base currency, which is how an
operator repoints Orbit at an Iranian aggregator without waiting for a build.

What decides whether rates move at all is egress, the same as webhooks: the API process must reach the feed on 443.
Prove it from this server, because reachability is not portable — re-measured from the development machine on
2026-12-08: `open.er-api.com` answered **200 in 0.42 s**, while `api.tgju.online` and `tgju.online` timed out at
8 s, and `cdn.tgju.org`, `open.currencyside.com` and `iranex.co` failed at once (000). So a free-market تومán
source is only advertiseable once the same probe passes from admetrix:

```bash
curl -s -o /dev/null -w '%{http_code} in %{time_total}s\n' -m 8 https://open.er-api.com/v6/latest/USD
```

A feed that is unreachable is not an error the user sees: the refresh answers `ok: false`, keeps the stored numbers
untouched, and writes no history row. Nothing prunes `CurrencyRates` yet — one row per currency per *move*, so a
hourly refresh of a stable feed costs almost nothing, but delete old rows whenever you like:

```sql
DELETE FROM CurrencyRates WHERE FetchedAtUtc < UTC_TIMESTAMP() - INTERVAL 365 DAY;
```

### Error reporting — a Sentry-compatible collector, no new process

Both hosts carry the Sentry SDK (`Sentry.AspNetCore` 7.1.0): `Orbit.Api` reports whatever `ApiErrorFilter` turns
into a 500, `Orbit.Web` reports whatever escapes a page and reaches the root `ErrorBoundary`. Glitchtip speaks the
Sentry wire protocol, so the stock SDK needs nothing else — the DSN is the whole configuration.

Like the rate worker, this adds **no process, no port, no supervisor program and no nginx rule**; it is an outbound
HTTPS call from a host that already runs.

| Key | Effect |
|---|---|
| `Orbit__Sentry__Dsn` | where reports go. Read by both hosts, one value covers both. **Empty or absent = disabled**: captures become local no-ops, no connection is attempted. |

What is deliberately *not* sent: performance spans and release-health sessions (`TracesSampleRate = null`,
`AutoSessionTracking = false`) — Glitchtip stores events and has no backend for either. Log lines arrive as
breadcrumbs rather than events (`MinimumEventLevel = None`), so one failure is one report instead of one per
logger, and `SendDefaultPii = false` keeps IP addresses, cookies and user names out of it.

Each host tags its reports (`component = api` / `web`), and the repository ships both `appsettings.json` files
with the development collector already filled in. That value is a write-only public key, but it is still an
address anybody can post to: a deployment that prefers its own project overrides the key in the environment, and
one that wants no reporting at all sets it empty.

Under §6 that override needs a line in the compose file: only the variables named in `docker-compose.yml` reach a
container, and this one is not among them, so a compose deployment reports wherever the image was built to report
until an `Orbit__Sentry__Dsn: ${ORBIT_SENTRY_DSN}` entry is added to both services.

Nothing needs an inbound port, but egress does: a collector reachable only from the LAN will not receive
anything from a host outside it, and the SDK dropping a report is silent by design — an unreachable tracker must
never become a second failure. Prove it from the server itself:

```bash
curl -s -o /dev/null -w '%{http_code} in %{time_total}s\n' -m 8 https://trace.admetrix.ir/api/1/store/
```

A `400`/`403`/`405` there is fine — it means the door exists and the empty, methodless request was refused. A timeout or `000` means
reports are being lost, the same way a webhook to an unresolvable host is.

### The product landing page (`marketing/`) — static, no build step

`marketing/` is the public introduction page: Persian, RTL, and completely separate from the product hosts. It calls
no API, needs no auth, holds no secret and has no build pipeline — `index.html`, `styles.css`, `hero.js`,
`fonts/`, `assets/` and `vendor/`. Publishing is copying the folder somewhere nginx (or any static host) serves.

Everything it needs is inside the folder, so it renders with no network access. `vendor/README.md` records the
version, byte count and sha256 of the two vendored files (three.js 0.170.0, MIT) and the font (Vazirmatn, OFL),
copied out of `src/Orbit.Ui/wwwroot/fonts`. Do not replace them with a CDN link: the hero would then break on an
intranet deployment, which is exactly the audience for the self-host tier.

Preview locally — the scratch server has no index fallback, so ask for the file:

```bash
cd marketing && node ../builds/.scratch/static-server.mjs 5310
# http://127.0.0.1:5310/index.html
```

As its own vhost, or beside the app:

```nginx
server {
    listen 443 ssl;
    server_name orbit-landing.example;
    root /www/orbit/landing;
    index index.html;

    # The 3 MB of vendor+font bytes are content-addressed by hand: re-upload when you edit them.
    location ~* \.(js|css|woff2|svg)$ {
        add_header Cache-Control "public, max-age=604800";
    }
}
```

Nothing here is routed through the app's nginx rules: no `/api`, no `location ^~ /`, no WebSocket — and the page
must stay that way. Its job is description, so the rule for editing it is the one from the plan: a capability may be
stated as available only if it works in the build being shipped, and everything else (حسابداری، انبارداری،
AutoPilot، شبکه‌های اجتماعی، iOS، مک، استور افزونه‌ها، نرخ بازار آزاد) keeps a visible
`<span class="badge badge--soon">به‌زودی</span>`. Prices are the commercial policy agreed for the tiers, not an
in-app quota — the page says so under the table, because the code does not enforce it.

## 6. Docker Compose — `deploy/`

The stack ships as `deploy/docker-compose.yml` (API + Blazor host, **no database service**),
`deploy/Dockerfile` (argument-selected project), `deploy/compose.env.example` and a root `.dockerignore`.
Both containers run on `network_mode: host` and attach to the MySQL/MariaDB that is **already installed on
the server**, so no image is pulled for the database and `127.0.0.1:3306` inside the container is the server's
own listener. They are **not build-verified on the development machine** — no Docker daemon was running when
they were written, and this box has no glibc Linux runtime either (§1 notes). `docker compose config` passes,
and it was the check that caught the shape of these files; run a staging `up -d --build` before pointing
anything real at it.

`network_mode: host` is a Linux feature. On Docker Desktop for Windows or macOS the container keeps its own
namespace, so the database connection and both listen ports simply do not work there.

```bash
cd deploy
cp compose.env.example .env            # the existing db account, the signing key, the public url
P=/www/server/panel/plugin/supervisor  # confirm with `ps -ef | grep supervisord` (§5.1)
supervisorctl -c $P/supervisord.conf stop orbit-api orbit-web
docker compose up -d --build           # the ports are shared with the host, so nothing may hold them
docker compose ps                      # api and web must reach healthy
curl -fsS http://127.0.0.1:1323/health
```

To go back: `docker compose down` and `supervisorctl -c $P/supervisord.conf start orbit-api orbit-web`. The
volumes (`orbit-attachments`, `orbit-telefonchy`) survive `down` without `-v`, but uploads in them are separate
from the host tree at `/www/orbit.home/`, so do not run both stacks against each other expecting one file set.

What the files do, and why:

- **`network_mode: host`, ports 1323/1322, bound to `127.0.0.1`.** That is exactly the triangle the AAPanel
  vhost already proxies to (§1.0.1), so nginx needs no edit and nothing listens on the public interface. There
  is no `ports:` mapping — with host networking it would be ignored, and compose rejects the combination.
- **Stop the supervisor programs first.** The `builds/linux/` binaries bind the same two loopback ports; a
  container that starts while they run dies with `EADDRINUSE` in the log.
- **The database account is the one the panel already created**, so `ORBIT_DB_USER`/`ORBIT_DB_PASSWORD` in
  `deploy/.env` are the panel values, not new ones. Two consequences of host networking are worth remembering:
  the connection arrives over loopback, so the grant must be for `'orbit_crm'@'localhost'` (`…@'127.0.0.1'`
  alone does not match), and `MigrateOnStartup=true` means that account needs DDL rights, not just SELECT.
- **`global.json` is in `.dockerignore` on purpose.** It pins SDK `10.0.301` for the MAUI workload band
  (§5 notes); the image has no mobile workloads and the `sdk:10.0` patch band moves, so honoring the pin would
  fail the restore. `tests/`, `builds/` (the 99 MB zip) and `**/appsettings.Development.json` are excluded for
  the same reason they are excluded from the Linux bundle.
- **Framework-dependent publish.** The self-contained single files in `builds/linux/` exist because a bare
  host has no runtime; `aspnet:10.0` already does.
- **`DOTNET_SYSTEM_GLOBALIZATION_PREDEFINED_CULTURES_ONLY=false`** in the image — the base image trims
  cultures and the UI needs `fa-IR` plus `PersianCalendar`. Without it the Jalali date handling throws for
  reasons that look like a database problem.
- **The image runs as `app`, and creates `/var/lib/orbit/{attachments,telefonchy}` at build time** so the named
  volumes inherit writable ownership on first mount. `Orbit__Storage__Attachments` and
  `Orbit__Storage__Telefonchy` point at them: left unset, both fall back to `<AppContext.BaseDirectory>/storage`,
  i.e. inside `/app`, and the next image build deletes every upload (§1.0.1 notes the same trap on the host).
- **`Orbit__ApiClient__BaseUrl=http://127.0.0.1:1323`** — the API's real port on the shared namespace. It is
  the same value `orbit.env` uses for the non-container deployment; a compose service name would be wrong here.
- **`Orbit__Integrations__PublicBaseUrl` must be the public https URL**, not a loopback address, or the
  telefonchy webhook registration points at something the provider cannot call (§1.0.1 notes).
- **No `depends_on` for the database, because there is no database service.** If MySQL is still starting,
  `DbBootstrap.MigrateAsync` retries 5 times and `restart: unless-stopped` boots the process again.
- **Healthchecks are TCP connects, not `/health` curls**, because the base image has no curl, and they read
  `$ORBIT_HEALTH_PORT` so they follow `ORBIT_API_PORT`/`ORBIT_WEB_PORT` instead of hardcoding a number. Still a
  real signal for the API: `Program.cs` migrates and seeds *before* Kestrel binds, so a listening port means the
  schema came up. `curl http://127.0.0.1:1323/health` from the host is the readable version.
- **The server's own database may be MariaDB.** Connector/NET does not support MariaDB; the migration-lock
  crash it caused at boot is fixed (`MariaDbMySqlHistoryRepository`, §3 notes), but nothing past boot is
  covered by that. If a container database is ever wanted instead, prefer `mysql:9`.

The API container performs its own migrations at boot (`DbBootstrap.MigrateAsync`, 5 retries), which is
why `api` is the only service that touches the schema; the first `up` also seeds the baseline.

### 6.1 The demo stack — `deploy/docker-compose.demo.yml`

A showroom instance for pointing at prospects, and one variable is the whole feature: **`IS_DEMO=on`**.

```bash
cd deploy
cp compose.demo.env.example .env.demo        # two throwaway db passwords + a signing key
docker compose --env-file .env.demo -f docker-compose.demo.yml up -d --build
open http://localhost:1422                   # any name, any password, pick a seat on the login screen
docker compose --env-file .env.demo -f docker-compose.demo.yml down -v    # wipe it; the next up reseeds
```

Nothing here is shared with the production stack, which is the point: `compose.demo.env.example` feeds a
file named `.env.demo` (git-ignored, like `.env`), the demo gets its **own** `mysql:9` container, its own
volumes (`orbit-demo-db`, `orbit-demo-attachments`, `orbit-demo-telefonchy`) and its own project name
(`orbit-demo`), so it can run on the same host as `orbit-crm` without either one touching the other. Unlike
§6 this file uses a bridge network with compose service names instead of `network_mode: host`, so it behaves
the same on Docker Desktop for Windows and macOS, and only one port is published — `1422` for the web host,
deliberately not `1322`, so a forgotten demo can never take the live listener. Like §6, it is not
build-verified on a development machine: `docker compose config` passes, and a staging `up -d --build` is the
first real run.

What the switch does, and what it costs:

- **The refusal is the message.** Every create, update and delete answers
  «این نسخه نمایشی است؛ در نسخه دمو هیچ چیز تغییر نمی‌کند.» with HTTP 400 and the machine tag
  `demo_readonly`, so a client can recognise one without matching prose. The same sentence is the shell
  banner (`نسخه نمایشی`) and the text under the login form.
- **It guards three doors, not one.** An MVC resource filter refuses the write verbs before a controller is
  even constructed; an EF `SaveChanges` interceptor refuses any save that would change a row, which is what
  catches an in-process call; and the MCP server refuses its write tools by name, because every tool call is
  one POST to `/api/mcp` and a verb cannot tell `orbit_list_leads` from `orbit_create_lead`. REST, the web
  app, the mobile app and an AI client therefore all hear the same answer.
- **Only persistence is refused.** Forms, dialogs, pickers, detail cards, boards and exports stay exactly as
  they are in production — a visitor is meant to click through the product, not to be shown a wall. Reads,
  `HEAD` and `OPTIONS` are untouched, and so is `POST /api/messaging/preview`, which changes nothing even
  though it takes a body.
- **Signing in is the one write a demo performs.** `auth/login`, `auth/refresh` and `auth/logout` opt out of
  the verb filter and the session rows they write (`RefreshToken`) are exempt inside the save guard; nothing
  else is exempt. Any name and any password open a seat, and the role picker on the login screen decides
  which of the three seeded sales seats it is — typing a real account name still opens that account, which is
  how a presenter shows that the same pages look different per scope.
- **The first boot seeds itself.** `IS_DEMO=on` implies `SeedDemoData=true` in `Program.cs`, and the seeder
  runs inside the one exception the guard makes (`IDemoMode.AllowSystemWrites`), so an operator sets a
  variable rather than remembering two.
- **No outbound call leaves the box.** The webhook dispatcher, both messaging queues and their status poll,
  the exchange-rate timer and the telefonchy sync worker are all skipped, and the compose file additionally
  pins each of their host keys to `false` — belt and braces, so a demo cannot spend SMS credit or push events
  at somebody's receiver even if the switch is removed and forgotten.
- **A demo has no audit trail of its own.** `AuditSaveChangesInterceptor` returns early while the switch is
  on, which is also why the seeded dataset carries its own curated history: the changes a visitor *would*
  have made are not recorded, because they did not happen.
- **Rate limits are opened** (`100000` per minute on both partitions). A presenter pasting a dozen forms into
  a demo should not meet a 429 that no real customer ever caused.

`docs/API.md` §1.2 documents the answer shape; the published read-only key
`orbit_DEMOreadonly4f8b2c1a9e7d6053b2c1d4e7f0a3b6c9` is seeded into every demo database so an AI client can
be aimed at `/api/mcp` in front of an audience. Before a meeting, the whole contract above can be re-proved
against a running instance in one command — `node builds/demo-http-proof.mjs`, described in
[TESTING.md](file:///D:/Projects/.NET/Orbit/docs/TESTING.md) §4.

## 7. Release checklist

1. `mysqldump` the live schema and data (§8) — migrations run automatically and there is no rollback
   tooling in the repo.
2. Set `Orbit__Database__SeedDemoData=false`, leave `MigrateOnStartup=true`, and confirm no `IS_DEMO` survives in
   the environment (`systemctl show -p Environment orbit-api`, or the shell that starts the process) — one
   accidental `IS_DEMO=on` on a live host turns the workspace into a showroom that refuses every save (§6.1).
3. Rotate nothing in the database, but confirm `Orbit__Auth__SigningKey` is a production secret and is
   **not** the development value; changing it invalidates every issued access token (refresh tokens
   survive, they are a separate table).
4. Publish both hosts, deploy, `systemctl restart orbit-api orbit-web`.
5. Watch the log for `Orbit database schema is up to date.` and
   `بذرگذاری …` (or the "already populated, skipped" line).
6. `curl http://127.0.0.1:5080/health` → `{"status":"ok"}`. Then check the MCP route from outside the box:
   an unauthenticated `POST /api/mcp` must answer `401` (§5 — `404` means the proxy is not forwarding it,
   `200` means the bearer requirement is missing).
7. Change the password of every still-`Orbit@2026` account, then correct the currency rates in Settings.
8. Keep the charting library at the vendored 5.0.0 unless the license has been re-checked: every release
   after it is under ApexCharts' own dual license, not MIT (§5).
9. Client builds (§1.1 and §1.4) carry their own version numbers, and no build script raises them: bump
   `ApplicationVersion` (Android `versionCode`, and `Version`/`FileVersion` for the desktop exe) before a
   package goes to a phone or a PC that already has an older one, then
   `builds\android\build-android.ps1` / `builds\windows\build-win.ps1` + `ISCC orbit-setup.iss`, and stage with
   `builds\stage-apk.ps1 -Since <publish-start>` so a failed publish cannot be shipped under a fresh hash.

## 8. Backup and restore

The stateful parts are the MySQL database `orbit_crm` (name from `ConnectionStrings:Orbit`) and the
attachment folder (`Orbit__Storage__Attachments`; when unset,
`<AppContext.BaseDirectory>/storage/attachments`).

```bash
# backup — routines + triggers are not used by this schema, but keep the flags for safety
mysqldump --single-transaction --routines --triggers --set-gtid-purged=OFF \
  -u orbit -p orbit_crm | gzip > orbit_crm.$(date +%F).sql.gz

# attachments (files are written under <folder>/<leads|accounts|contacts|deals>/<guid>.<ext>)
tar -czf orbit_attachments.$(date +%F).tar.gz -C "$(dirname "$ORBIT_ATTACH_DIR")" "$(basename "$ORBIT_ATTACH_DIR")"
```

```bash
# restore into an empty schema
mysql -u root -p -e "CREATE DATABASE orbit_crm CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;"
gunzip < orbit_crm.2026-12-06.sql.gz | mysql -u orbit -p orbit_crm
tar -xzf orbit_attachments.2026-12-06.tar.gz -C /var/lib/orbit
chown -R orbit:orbit /var/lib/orbit/attachments
```

Restore caveats that follow from the code:

- A dumped database already contains `__EFMigrationsHistory`, so `MigrateAsync` after a restore only
  applies migrations newer than the dump — do not restore onto a schema from a newer build.
- `refresh_tokens` rows hold only SHA-256 fingerprints; a database dump therefore does not hand out
  usable sessions, and restoring a dump keeps every existing user signed out only if you clear that
  table.
- Seeding will not run against a restored database (users exist), which is the intended behaviour.
- Attachments and their database rows must be restored together: `PhysicalPath` refuses any path
  outside the root and the app answers the Persian rule-violation message, so an orphaned row is
  unreadable but never escapes the folder.
