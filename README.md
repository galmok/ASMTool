# ASMTool
Firmware dumper and various utilities for PCI based ASMedia USB and SATA Controllers

It looks like all ICs in the ASM1x4x, ASM2x4x and ASM3x4x family use the same interface and share the same registers, but i only tested this with the ASM2142 Controller that i have in my system.

SATA controllers of the ASM106x/ASM116x family (e.g. the ASM1166) are also supported. The tool auto-detects the controller family, reads the SPI flash chip, and dumps the full flash contents.

# Why?
I'm having issues with my ASM2142 controller (lockup with USB 3.1 and large transfers), and i couldn't find a way to dump the current firmware.

The firmware updater can internally read the firmware, but it doesn't offer a way to save it.

# How to use
## Linux
Requires the .NET 8 SDK, a C compiler, and `libpci` development files (`libpci-dev` on Debian/Ubuntu, `pciutils-devel` on Fedora, `sys-apps/pciutils` on Gentoo).

Build with CMake (recommended):
```sh
cmake -B build
cmake --build build
```
The resulting `AsmTool` binary and `libAsmIoLinux.so` will be placed in `build/AsmTool/net8.0/`.

Alternatively, build the native library manually and place it next to the `AsmTool` executable (built with `dotnet build AsmTool/AsmTool.csproj`):
```sh
gcc -shared -fPIC -o libAsmIoLinux.so AsmTool/Linux/AsmIOLinux.c -lpci
```

Run tests with `dotnet test` (or `ctest --test-dir build`). Hardware access commands require root (`sudo`).

## Windows
You'll need `AsmIo.sys` (for 32bit Windows) or `AsmIo64.sys` (for 64bit Windows).

You will also need `asmiodll.dll`. You can find these files if you google `ASM2142 firmware`.
Download the firmware updater and you'll find the files in there.

For SATA controllers (ASM116x) the `asmiodll.dll` / `AsmIo.sys` shipped with the ASMedia ASM116x firmware updater (`RomUpdWin`) also work and additionally provide the SATA flash access.

Place all files next to the ASMTool executable (obtained by building this project)

## Commands
```sh
AsmTool list                                            # List detected ASMedia controllers (USB and SATA)
AsmTool flash_info                                      # Show flash chip, stored and running firmware versions
AsmTool flash_read [output.bin]                         # Dump SPI flash firmware (default: dump.bin)
AsmTool flash_write <firmware.bin> [--force] [--reset]  # Write and verify SPI flash firmware (USB only)
AsmTool mem_read [output.bin]                           # Dump 8051 RAM (default: mem.bin)
AsmTool fw_info <firmware.bin>                          # Inspect firmware image (and live chip rev if privileged)
AsmTool fw_set_type <firmware.bin> <2142|3142|3242> [output.bin]  # Patch chip type and recompute checksums/CRC-32s
AsmTool rom_version <firmware.rom>                      # Print the firmware version of a SATA ROM image
AsmTool rom_check <firmware.rom>                        # Validate the checksums of a SATA ROM image
```

`flash_info` and `flash_read` work on both families; the SATA (ASM106x/ASM116x) family is scanned first when no device is selected. `flash_info` on SATA prints the flash chip and the version stored in the flash, plus the version the controller reports as *running* - the two differ when the controller falls back to its built-in firmware because the flash image fails its checksum. SATA firmware versions are reported as `YYMMDD-build-rev` (for example `241025-0000-05`).

Use `-d <[domain:]bus:dev.func>` (e.g. `-d 06:00.0`) to select a specific controller when multiple ASMedia devices are present.

`flash_write` validates the image checksums/CRC-32s and controller chip type before unlocking flash (pass `--force` to override). Always dump a backup with `flash_read` before flashing. Pass `--reset` to soft-reset the 8051 core after writing, or reboot/power-cycle to load the new firmware.

`rom_version` and `rom_check` work on ROM image files only - no driver, controller or admin rights required. `rom_check` verifies every checksum an ASM1166 image carries; an image whose program CRC in the header (offset `0x11C`) was not recomputed after patching will be rejected by the controller, and `rom_check` reports exactly that.

# How to contribute?
You can either extend this program and add new functionality, or

open a new Issue and attach the firmware obtained by running this program, so that other users can update their firmwares or try older versions to see if they work better

# They are custom Intel 8051 cores!
It turns out ASMedia USB controllers are custom Intel 8051 cores, and the firmware file can be disassembled into i8051 assembly

# Security implications
It looks like this interface could be used to flash malicious code onto ASMedia chips, as explained by
https://chefkochblog.wordpress.com/2018/03/19/asmedia-usb-3-x-controller-with-keylogger-and-malware-risks/

The chip performs no signature checks on the code being flashed and, being a PCIe device, could abuse DMA to read and write arbitrary memory
