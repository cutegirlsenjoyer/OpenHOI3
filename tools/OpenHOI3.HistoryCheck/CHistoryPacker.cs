using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace OpenHOI3.HistoryCheck;

/// <summary>
/// A year's rows of one event type packed as the battle record packs a year (<c>CCombatReportBlock.Pack</c>): a format
/// byte, the number of rows, the block's own list of texts - each its length and its Latin-1 bytes, in the order first
/// met - then column by column, the hours as differences from the one before, every other figure as it is (a text as
/// its 1-based place in the block's list, 0 for none), each number a zigzag varint, and the whole deflated at the
/// smallest size. The varint is copied from there, where it is private.
/// </summary>
public static class CHistoryPacker
{
	private const byte Format = 1;

	public static byte[] Pack(CEventTable table, IReadOnlyList<long[]> rows, CStrings strings)
	{
		using var plain = new MemoryStream();
		plain.WriteByte(Format);
		WriteNumber(plain, rows.Count);

		// The block's own texts, in the order first met, and each row's texts as places in that list.
		var places = new Dictionary<long, long>();
		var texts = new List<long>();
		foreach (long[] row in rows)
		{
			for (int column = 0; column < table.Columns.Length; column++)
			{
				long number = row[column + 1];
				if (table.IsText[column] && number != 0 && !places.ContainsKey(number))
				{
					texts.Add(number);
					places[number] = texts.Count;
				}
			}
		}
		WriteNumber(plain, texts.Count);
		foreach (long number in texts)
		{
			byte[] bytes = System.Text.Encoding.Latin1.GetBytes(strings.Text(number));
			WriteNumber(plain, bytes.Length);
			plain.Write(bytes);
		}

		long previous = 0;
		foreach (long[] row in rows)
		{
			WriteNumber(plain, row[0] - previous);
			previous = row[0];
		}
		for (int column = 0; column < table.Columns.Length; column++)
		{
			foreach (long[] row in rows)
			{
				long figure = row[column + 1];
				WriteNumber(plain, table.IsText[column] && figure != 0 ? places[figure] : figure);
			}
		}

		using var packed = new MemoryStream();
		using (var deflate = new DeflateStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
		{
			plain.Position = 0;
			plain.CopyTo(deflate);
		}
		return packed.ToArray();
	}

	private static void WriteNumber(Stream stream, long value)
	{
		ulong bits = (ulong)((value << 1) ^ (value >> 63));
		while (bits >= 0x80)
		{
			stream.WriteByte((byte)(bits | 0x80));
			bits >>= 7;
		}
		stream.WriteByte((byte)bits);
	}
}
