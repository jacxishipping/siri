# Packaging strategy (not a completed installer)

Phase 1 is an unpackaged x64 self-contained development build: .NET runtime and Windows App SDK WinUI dependencies are deployed with the app, `WindowsPackageType=None`, asInvoker. The modular Microsoft.WindowsAppSDK.WinUI package avoids shipping unrelated AI/ML/widget components. Copy the entire output directory, never only the exe. Do not infer clean-machine compatibility from a developer-host launch; validate native VC++/Windows dependencies on the supported test image.

Before Phase 3 WinRT recognition, create a real MSIX project with unique identity, logos, appropriate microphone capability, privacy controls and supported target/minimum versions. Verify package identity and speech availability at runtime. A local signing certificate is not trusted or installed automatically. No signing key is checked in.

Phase 7 requires certificate procurement/storage, trusted signing, MSIX/App Installer update-channel decision, identity/version continuity, app-data migration, rollback policy, standard-user install/update/uninstall, SmartScreen/enterprise policy testing and a clean Windows 11 machine. Startup registration is explicit opt-in, never a silent Run-key edit. No installer, updater or signing completion is claimed today.
## Unsigned development publish validation

The app's publish target now includes its generated `JXAssistant.App.pri` and loose XBF files; an earlier publish without these actually opened a startup-failure dialog. The separately built self-contained UIA helper must remain complete under `AutomationHost`, not be copied as a lone apphost into the primary directory. Build and publish copy that directory explicitly; it currently adds about 172 MiB. Do not trim it or infer production performance/clean-machine readiness from the existing-host tests.

After the documented bootstrap/locked restore:

```powershell
.\.tools\dotnet\dotnet.exe publish .\src\JXAssistant.App\JXAssistant.App.csproj -c Release -p:Platform=x64 --no-restore -o .\.artifacts\publish\jx
.\scripts\Smoke-Test.ps1 -Configuration Release -ApplicationDirectory .\.artifacts\publish\jx
.\scripts\Test-Desktop.ps1 -Configuration Release -ApplicationDirectory .\.artifacts\publish\jx
```

The isolated published startup/database/exit and owned-window UIA workflow have local evidence in docs/DESKTOP_TASKS.md. Signing, package identity, standard-user clean install, distribution/update/rollback, startup opt-in and uninstall/data migration are still release gates. No signing key, trusted certificate, installer or update service was created or claimed.
