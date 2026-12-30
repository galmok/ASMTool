#region License
/*
 * Copyright (C) 2026 Bernhard Ege <galmok@gmail.com>
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */
#endregion
using System;
using System.IO;

namespace AsmTool
{
	/// <summary>
	/// Validates the checksums of an ASM116x SATA ROM image.
	///
	/// An image begins with a 256-byte block that holds the boot address and
	/// PCIe lane settings, followed by a header block at 0x100 (magic "ASMT")
	/// and a directory block at 0x200. The header stores the program location
	/// and its CRC-32 big-endian; the directory stores address/size/CRC-32
	/// triples little-endian for the option-ROM area, the header block, the
	/// program and an optional (normally all-zero) fourth part. Both blocks
	/// carry a trailing 8-bit checksum over all their preceding bytes.
	///
	/// The header and the directory each carry a CRC-32 of the program. When a
	/// program is modified without re-computing the header copy, the two
	/// disagree; the controller then refuses the image and keeps running its
	/// built-in firmware instead.
	///
	/// CRC-32 is the standard reflected polynomial used by zlib.
	/// </summary>
	public static class AsmSataRomCheck
	{
		/// <summary>16-byte signature that opens both the header (0x104) and the directory (0x200).</summary>
		public static readonly byte[] Signature =
		{
			0x2C, 0x47, 0x67, 0x21, 0xF2, 0x73, 0x90, 0x47,
			0x88, 0xF4, 0x26, 0x0C, 0xB1, 0x3E, 0x3E, 0x98
		};

		public const int HeaderOffset = 0x100;
		public const int DirectoryOffset = 0x200;

		// Header block fields (big-endian).
		public const int HdrProgramAddress = 0x114;
		public const int HdrProgramSize = 0x118;
		public const int HdrProgramCrc = 0x11C;
		public const int HdrChecksum = 0x12F;

		// Directory block entries (little-endian address/size/CRC-32 triples).
		public const int DirDrivers = 0x220;
		public const int DirHeader = 0x230;
		public const int DirProgram = 0x240;
		public const int DirExtra = 0x250;
		public const int DirImageSize = 0x2F4;
		public const int DirChecksum = 0x2FF;

		/// <summary>
		/// Verifies every checksum in <paramref name="data"/>, writing a report to
		/// <paramref name="output"/>. Returns the number of problems found, or -1
		/// when the file is too small to be an image at all.
		/// </summary>
		public static int Check(byte[] data, TextWriter output) {
			if (data.Length < DirectoryOffset + 0x100) {
				output.WriteLine("File is too small to be an ASM116x firmware image.");
				return -1;
			}

			uint headerBase;
			if (!AsmSataFwVersion.TryAsmtHeader(data, data.Length, out headerBase)) {
				output.WriteLine("No ASMT header at 0x100: this is not an ASM116x firmware image.");
				return -1;
			}

			int problems = 0;

			output.WriteLine($"File size  : 0x{data.Length:X} ({data.Length} bytes)");

			output.WriteLine($"Signature 0x104 : {CheckSignature(data, 0x104)}");
			output.WriteLine($"Signature 0x200 : {CheckSignature(data, DirectoryOffset)}");

			uint progAddr = ReadBe(data, HdrProgramAddress);
			uint progSize = ReadBe(data, HdrProgramSize);
			uint hdrProgCrc = ReadBe(data, HdrProgramCrc);
			output.WriteLine($"Program    : address 0x{progAddr:X}, size 0x{progSize:X}");

			uint actualProgCrc;
			bool progInBounds = progAddr + progSize <= (uint)data.Length;
			if (progInBounds) {
				actualProgCrc = Crc32(data, (int)progAddr, (int)progSize);
				bool ok = actualProgCrc == hdrProgCrc;
				output.WriteLine($"CRC32(program) at 0x{HdrProgramCrc:X} : {Hex(hdrProgCrc)} {Tag(ok)}");
				if (!ok) {
					problems++;
					output.WriteLine($"             expected {Hex(actualProgCrc)}.");
				}
			} else {
				actualProgCrc = 0;
				output.WriteLine($"CRC32(program) at 0x{HdrProgramCrc:X} : program range is outside the file.");
				problems++;
			}

			problems += CheckSum8(data, HeaderOffset, HdrChecksum, "Checksum 0x12F", output);

			problems += CheckRecord(data, DirDrivers, "drivers ", output);
			problems += CheckRecord(data, DirHeader, "header  ", output);
			problems += CheckRecord(data, DirProgram, "program ", output);
			problems += CheckRecord(data, DirExtra, "extra   ", output);

			uint dirProgCrc = ReadLe(data, DirProgram + 8);
			if (progInBounds && dirProgCrc != hdrProgCrc) {
				problems++;
				output.WriteLine(
					"NOTE: the program CRC in the header (0x11C) differs from the one in the directory.");
				output.WriteLine(
					"      The controller checks 0x11C; it will reject this image and keep running");
				output.WriteLine(
					"      its built-in firmware. All checksum fields must be recomputed after patching.");
			}

			uint imageSize = ReadLe(data, DirImageSize);
			bool sizeOk = imageSize == 0x20000 || imageSize == 0x40000;
			output.WriteLine($"Image size 0x2F4 : 0x{imageSize:X} {Tag(sizeOk)}");
			if (!sizeOk) {
				problems++;
			}
			if (data.Length > imageSize) {
				output.WriteLine($"             trailing data after the image (0x{(uint)data.Length - imageSize:X} bytes);");
				output.WriteLine("             typical for a dump of a larger flash chip, not an error.");
			}

			problems += CheckSum8(data, DirectoryOffset, DirChecksum, "Checksum 0x2FF", output);

			long versionAt = progAddr + AsmSataFwVersion.AsmtVersionDelta;
			if (progInBounds && versionAt + AsmSataFwVersion.VersionLen <= data.Length) {
				ulong ver = AsmSataFwVersion.ReadVersion(data, (int)versionAt);
				output.WriteLine($"Firmware   : {AsmSataFwVersion.Format(ver)}");
			}

			output.WriteLine(problems == 0
				? "Result     : OK, all checksums consistent."
				: $"Result     : {problems} problem(s) found.");
			return problems;
		}

		static string CheckSignature(byte[] data, int offset) {
			for (int i = 0; i < Signature.Length; i++) {
				if (data[offset + i] != Signature[i]) {
					return "MISMATCH";
				}
			}
			return "OK";
		}

		/// <summary>Verifies one directory record: address/size/CRC-32 triple at <paramref name="offset"/>.</summary>
		static int CheckRecord(byte[] data, int offset, string label, TextWriter output) {
			uint addr = ReadLe(data, offset);
			uint size = ReadLe(data, offset + 4);
			uint crc = ReadLe(data, offset + 8);
			if (addr == 0 && size == 0 && crc == 0) {
				output.WriteLine($"{label}0x{offset:X} : all zero");
				return 0;
			}
			if (addr + size > (uint)data.Length) {
				output.WriteLine($"{label}0x{offset:X} : address 0x{addr:X}, size 0x{size:X}: outside the file.");
				return 1;
			}
			uint actual = Crc32(data, (int)addr, (int)size);
			bool ok = actual == crc;
			output.WriteLine($"{label}0x{offset:X} : address 0x{addr:X}, size 0x{size:X}, CRC {Hex(crc)} {Tag(ok)}");
			if (ok) {
				return 0;
			}
			output.WriteLine($"             expected {Hex(actual)}.");
			return 1;
		}

		/// <summary>Verifies the trailing 8-bit sum of a 256-byte block.</summary>
		static int CheckSum8(byte[] data, int blockStart, int checksumOffset, string label, TextWriter output) {
			int sum = 0;
			for (int i = blockStart; i < checksumOffset; i++) {
				sum += data[i];
			}
			byte expected = (byte)(sum & 0xFF);
			bool ok = data[checksumOffset] == expected;
			output.WriteLine($"{label} : {data[checksumOffset]:X2} {Tag(ok)}");
			if (!ok) {
				output.WriteLine($"             expected {expected:X2}.");
			}
			return ok ? 0 : 1;
		}

		static string Tag(bool ok) => ok ? "OK" : "MISMATCH";

		static string Hex(uint v) => $"0x{v:X8}";

		static uint ReadBe(byte[] data, int offset) {
			return ((uint)data[offset] << 24)
				| ((uint)data[offset + 1] << 16)
				| ((uint)data[offset + 2] << 8)
				| data[offset + 3];
		}

		static uint ReadLe(byte[] data, int offset) {
			return data[offset]
				| ((uint)data[offset + 1] << 8)
				| ((uint)data[offset + 2] << 16)
				| ((uint)data[offset + 3] << 24);
		}

		static uint[]? _crcTable;

		/// <summary>Standard reflected CRC-32 (polynomial 0xEDB88320) over a byte range.</summary>
		public static uint Crc32(byte[] data, int offset, int length) {
			uint[] table = _crcTable ??= BuildCrcTable();
			uint crc = 0xFFFFFFFF;
			for (int i = 0; i < length; i++) {
				crc = table[(crc ^ data[offset + i]) & 0xFF] ^ (crc >> 8);
			}
			return crc ^ 0xFFFFFFFF;
		}

		static uint[] BuildCrcTable() {
			uint[] table = new uint[256];
			for (uint n = 0; n < 256; n++) {
				uint c = n;
				for (int k = 0; k < 8; k++) {
					c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
				}
				table[n] = c;
			}
			return table;
		}
	}
}
