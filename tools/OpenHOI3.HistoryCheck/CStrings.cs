using System;
using System.Collections.Generic;

namespace OpenHOI3.HistoryCheck;

/// <summary>
/// Every text an event holds - a country's tag, a unit type, a law's name - kept once and referred to by its number, as
/// the battle record refers to a tag by its place in its block's list of tags.
/// </summary>
public sealed class CStrings
{
	private readonly Dictionary<string, long> _numbers = new(StringComparer.Ordinal);
	private readonly List<string> _texts = new();

	/// <summary>The number of a text, 0 for none, made the first time it is met.</summary>
	public long Of(string? text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return 0;
		}
		if (!_numbers.TryGetValue(text, out long number))
		{
			_texts.Add(text);
			number = _texts.Count;
			_numbers[text] = number;
		}
		return number;
	}

	/// <summary>The text of a number.</summary>
	public string Text(long number) => number == 0 ? "" : _texts[(int)number - 1];

	/// <summary>Every text kept, and its characters: what holding them costs.</summary>
	public (int Count, long Characters) Size()
	{
		long characters = 0;
		foreach (string text in _texts)
		{
			characters += text.Length;
		}
		return (_texts.Count, characters);
	}
}
