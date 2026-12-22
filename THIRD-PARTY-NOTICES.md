# Third-party software

Reviewed 21 December 2026 from the texts named here. This is an engineering reading, not legal advice.

| Part | Version | Licence | How it is used | Obligations met by |
| --- | --- | --- | --- | --- |
| WireGuardNT `wireguard.dll` | 1.1 | WireGuard LLC Prebuilt Binaries License | Shipped unmodified, loaded and called only through `wireguard.h`'s API | Allowed "alongside other software that uses the Software only via the Permitted API" (3d). Licence shipped. Not renamed or modified. No endorsement implied |
| `wireguard.h` | 1.1 | GPL-2.0 **or** MIT | Structure layouts written from it | Used under MIT |
| NOCA Computer Controller | 0.0.1-belay.2, Omni Wellness fork | Apache-2.0 | Built from our public fork and run as a separate process. Changes: Windows properties are read in one request, one program's windows are listed directly, and an action can be asked for without a second reading of the window | Licence and `THIRD-PARTY.txt` shipped; attribution and the fact of modification in `NOTICE`; the changed file says so |
| BouncyCastle.Cryptography | 2.6.2 | MIT | Linked | Listed here and in the BOM |
| QRCoder | 1.7.0 | MIT | Linked | Same |
| .NET runtime, ASP.NET Core, WPF | 10.0 | MIT | Shipped, self-contained | Same |
| CsWin32 | 0.3 | MIT | Writes declarations at build time; none of it is in the app | Same |
| WiX Toolset | 5.0.2 | MS-RL | Builds the installer; none of it is in the app | Version 6 and later ask a maintenance fee of commercial users |

**Not used, on purpose:** `tunnel.dll` from wireguard-windows. Its licence was not established and it would add DNS and
default-route behaviour this product must not have. NOCA's terminal and browser controllers are never unpacked.

**For counsel before release:** Belay Connect itself is under the PolyForm Noncommercial License 1.0.0, whose text counts
charities and public health organizations as noncommercial whatever they are paid; confirm that is intended, and the agreement
paying clinics will have in its place. Also: NOCA's executable is packed with PyInstaller (GPL-2.0 with an exception for packed
programs) and contains Python packages listed in NVIDIA's `THIRD-PARTY.txt`; confirm that list covers the one executable
shipped here. WireGuard's trademark rules limit how its name may appear in marketing.
