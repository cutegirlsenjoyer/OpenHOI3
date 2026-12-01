using System;
using System.Collections.Generic;

namespace OpenHOI3.HistoryCheck;

/// <summary>
/// One type of history event: its name, its columns after the hour, which of them are texts (numbers of
/// <see cref="CStrings"/>), and every row captured, each the hour it happened at and its figures, in the order they
/// happened.
/// </summary>
public sealed class CEventTable
{
	public string Name { get; }

	/// <summary>The columns after the hour.</summary>
	public string[] Columns { get; }

	/// <summary>Whether each column is a text, packed by a block's own list of texts.</summary>
	public bool[] IsText { get; }

	/// <summary>Moves are what the history leaves out "without moves".</summary>
	public bool IsMove { get; }

	public List<long[]> Rows { get; } = new();

	public CEventTable(string name, string columns, bool isMove = false)
	{
		Name = name;
		string[] parts = columns.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		Columns = new string[parts.Length];
		IsText = new bool[parts.Length];
		for (int i = 0; i < parts.Length; i++)
		{
			IsText[i] = parts[i].StartsWith('$');
			Columns[i] = parts[i].TrimStart('$');
		}
		IsMove = isMove;
	}

	/// <summary>A row: the hour, then one figure for each column.</summary>
	public void Add(long hour, params long[] figures)
	{
		if (figures.Length != Columns.Length)
		{
			throw new ArgumentException($"{Name}: {figures.Length} figures for {Columns.Length} columns");
		}
		var row = new long[figures.Length + 1];
		row[0] = hour;
		Array.Copy(figures, 0, row, 1, figures.Length);
		Rows.Add(row);
	}

	/// <summary>
	/// What the rows take in memory unpacked, as .NET lays them out on 64 bits: each a long[] - a 24-byte header and 8
	/// bytes a figure - and its reference in the list.
	/// </summary>
	public long MemoryBytes()
	{
		long perRow = 24 + 8L * (Columns.Length + 1) + 8;
		return perRow * Rows.Count;
	}
}
