# Windows dogfood in a throwaway UTM VM

Runs `scripts/dogfood/windows.mjs` on a real Windows 11 desktop (ARM64, in UTM on a Mac) instead of
the `windows-latest` runner (x64 Windows Server). Desktop Windows has Store Notepad and Calculator
that hand off to another process and own several windows, which the runner never shows.

```sh
scripts/dogfood/utm-windows/run.sh [out-dir] [git-ref]   # about 4 min: clone, boot, build, dogfood, delete
```

## One-time golden VM (`pantomima-win-base`)

1. In UTM, create a Windows VM `pantomima-win-base`: 4 CPUs, 4 GB RAM, 40 GB disk, TPM, UEFI,
   shared network. Attach a Windows 11 ARM64 ISO and an unattend ISO holding `Autounattend.xml`
   (set `<PASSWORD>`), `setup.ps1` (set `<SSH_PUBLIC_KEY>`), UTM's guest tools exe and its `Drivers\`.
   Keep the key pair in `~/VMs/pantomima-win/id_ed25519` (or set `KEY_DIR`).
2. Boot. The firmware may drop to the UEFI shell: type `fs0:\EFI\BOOT\BOOTAA64.EFI` and press a key
   at "Press any key to boot from CD". Setup is unattended up to the desktop; `setup.ps1` then installs
   the guest tools and sshd, turns Windows Update off and adds the `PantoRun` task, which runs
   commands in the logged-on desktop session (UI Automation does not see the desktop from ssh).
3. Over ssh (PowerShell, as admin):
   ```powershell
   winget install --id Git.Git -e --silent --scope machine --accept-package-agreements --accept-source-agreements
   winget install --id OpenJS.NodeJS.22 -e --silent --scope machine --accept-package-agreements --accept-source-agreements
   winget install --id 7zip.7zip -e --silent --scope machine --accept-package-agreements --accept-source-agreements
   Set-ExecutionPolicy RemoteSigned -Scope LocalMachine   # npm.ps1 is blocked otherwise
   npm i -g pnpm@10
   vs_BuildTools.exe --quiet --wait --norestart --nocache --add Microsoft.VisualStudio.Component.VC.Tools.ARM64 --add Microsoft.VisualStudio.Component.Windows11SDK.26100
   rustup-init.exe -y --profile minimal                    # aarch64-pc-windows-msvc
   Add-MpPreference -ExclusionPath C:\pantomima,$HOME\.cargo,$HOME\.rustup
   git clone https://github.com/manezhnow/pantomima C:\pantomima
   cd C:\pantomima; cargo build --release -p pantomima-driver; pnpm install --frozen-lockfile; pnpm build
   ```
   Defender stays on: a script that turns it off gets blocked by AMSI. Then `Stop-Computer`.

Refresh now and then: start the base, `git pull` and build over ssh, delete `C:\pantomima\dogfood-results`,
`Stop-Computer`. Run only one of the base and a clone at a time.
