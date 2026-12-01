// OpenHOI3.HistoryCheck <install folder> <until year> replay=FILE [enhanced] [hash] [out=FOLDER]
//
// Plays a recording back as `OpenHOI3.SaveCheck headless <install> <year> [enhanced] [hash] replay=FILE` does - the same
// new game, the same rules, the same hours - and captures the history of it as it goes (CHistoryCapture), only reading.
// With `hash` it writes each midnight's hash line as that run does, so the two can be set side by side. At the end it
// packs each event type a year a block as the battle record is packed (CHistoryPacker) and writes, per year, how many
// events of each type, their packed size, the playback's time and the capture's, and the memory the events hold.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenHOI3.Content;
using OpenHOI3.Content.Definitions;
using OpenHOI3.Content.Map;
using OpenHOI3.HistoryCheck;
using OpenHOI3.Lua;
using OpenHOI3.Sim;
using OpenHOI3.Sim.Replay;
using OpenHOI3.Sim.Rules;
using OpenHOI3.Sim.Script;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (args.Length < 3 || !int.TryParse(args[1], out int untilYear)
	|| args.FirstOrDefault(a => a.StartsWith("replay=", StringComparison.Ordinal)) is not { } replayArgument)
{
	Console.Error.WriteLine("usage: OpenHOI3.HistoryCheck <install folder> <until year> replay=FILE [enhanced] [hash] [out=FOLDER]");
	return 2;
}
string replayFrom = replayArgument["replay=".Length..];
bool hash = args.Contains("hash");
string outFolder = args.FirstOrDefault(a => a.StartsWith("out=", StringComparison.Ordinal))?["out=".Length..] ?? ".";
Directory.CreateDirectory(outFolder);

// The game as the headless run makes it (CHeadlessTrial): the install, its texts, countries, map and Lua, the new game
// with its two first days, no country played, the script report kept, and the rules - all before the recording opens.
var loading = Stopwatch.StartNew();
var warnings = new List<string>();
CDirectorySettings directories = CDirectorySettings.At(args[0]);
CLocalisation localisation = CLocalisation.Load(directories, warn: warnings.Add);
CCountries countries = CCountries.Load(directories, localisation, warnings.Add);
CMap map = CMap.Load(directories, warnings.Add);
var luaReports = new List<string>();
using var scripts = new CAiScripts(directories, luaReports.Add);
CGameState state = CGameStateLoader.LoadStart(directories, map, localisation, countries, warnings.Add, aiScripts: scripts);
state.Played.Clear();
state.ScriptReport = new CScriptReport();
if (args.Contains("enhanced") && !state.Rules.Enhanced)
{
	state.Rules.CopyFrom(new CRules(Array.Empty<EFix>()));
}
Console.WriteLine($"a new game, {state.Date}, nobody playing, loaded in {loading.ElapsedMilliseconds} ms; enhanced {state.Rules.Enhanced}");
var simulation = new CSimulation(state);
using CReplayFile replayFile = CReplayFile.Open(replayFrom, state);
state.Replay = CReplay.Replaying(replayFile);
Console.WriteLine($"replaying the AI from {replayFrom}");

var capture = new CHistoryCapture(state);
capture.Begin();

CDate end = new(untilYear, 1, 1);
var clock = Stopwatch.StartNew();
var yearClock = Stopwatch.StartNew();
long spentAtYearStart = 0;
var years = new List<(int Year, long PlaybackMs, long CaptureMs)>();
while (state.Date < end)
{
	CDate before = state.Date;
	simulation.RunHours(1);
	bool dayTurned = state.Date != before;
	capture.AfterHour(dayTurned, dayTurned && state.Date.Day == 1);
	if (!dayTurned)
	{
		continue;
	}
	if (hash)
	{
		ulong[] parts = CStateHash.Of(state);
		Console.WriteLine($"  {state.Date} hash {CStateHash.Whole(parts):x16} " +
			string.Join(" ", parts.Select((part, i) => $"{CStateHash.Parts[i]} {part:x16}")));
	}
	if (state.Date.Year != before.Year)
	{
		long spent = capture.Spent.ElapsedMilliseconds;
		years.Add((before.Year, yearClock.ElapsedMilliseconds, spent - spentAtYearStart));
		Console.WriteLine($"   {before.Year} run in {yearClock.ElapsedMilliseconds / 1000.0:0.0} s, the capture's part {(spent - spentAtYearStart) / 1000.0:0.0} s");
		spentAtYearStart = spent;
		yearClock.Restart();
	}
}
Console.WriteLine($"== the run: to {state.Date} in {clock.ElapsedMilliseconds / 1000.0:0.0} s, the capture's part {capture.Spent.ElapsedMilliseconds / 1000.0:0.0} s ==");

// Memory: what the events hold unpacked, counted from their layout, and the process's whole heap for comparison.
long eventBytes = capture.MemoryBytes();
long heap = GC.GetTotalMemory(forceFullCollection: true);

// Packing, a year a block for each type.
static int YearOf(long hour) => CDate.FromDayNumber((int)(hour / CGameState.HoursPerDay)).Year;
var report = new StringBuilder();
var tsv = new StringBuilder("year\ttype\tevents\tpacked_bytes\n");
var totals = new SortedDictionary<int, (long With, long Without, long Events)>();
foreach (CEventTable table in capture.Tables)
{
	foreach (var group in table.Rows.GroupBy(row => YearOf(row[0])).OrderBy(g => g.Key))
	{
		List<long[]> rows = group.ToList();
		int bytes = CHistoryPacker.Pack(table, rows, capture.Strings).Length;
		tsv.Append($"{group.Key}\t{table.Name}\t{rows.Count}\t{bytes}\n");
		var (with, without, events) = totals.GetValueOrDefault(group.Key);
		totals[group.Key] = (with + bytes, without + (table.IsMove ? 0 : bytes), events + rows.Count);
	}
}
File.WriteAllText(Path.Combine(outFolder, "events-by-year.tsv"), tsv.ToString());

report.AppendLine("# History capture: the extractor's figures");
report.AppendLine();
report.AppendLine("| Year | Playback + extractor | of it, the capture | Events | History packed, with moves | without moves |");
report.AppendLine("| --- | --- | --- | --- | --- | --- |");
foreach ((int year, long playback, long captureMs) in years)
{
	var (with, without, events) = totals.GetValueOrDefault(year);
	report.AppendLine($"| {year} | {playback / 1000.0:0.0} s | {captureMs / 1000.0:0.0} s | {events:N0} | {with / 1024.0:0.0} KB | {without / 1024.0:0.0} KB |");
}
report.AppendLine();
report.AppendLine("## Per event type, all years");
report.AppendLine();
report.AppendLine("| Type | Events | Packed | Share |");
report.AppendLine("| --- | --- | --- | --- |");
long all = totals.Values.Sum(t => t.With);
var byType = tsv.ToString().Split('\n').Skip(1).Where(line => line.Length > 0).Select(line => line.Split('\t'))
	.GroupBy(cells => cells[1]).Select(g => (Type: g.Key, Events: g.Sum(c => long.Parse(c[2])), Bytes: g.Sum(c => long.Parse(c[3]))))
	.OrderByDescending(t => t.Bytes).ToList();
foreach (var (type, events, bytes) in byType)
{
	report.AppendLine($"| {type} | {events:N0} | {bytes / 1024.0:0.0} KB | {(all == 0 ? 0 : 100.0 * bytes / all):0.0}% |");
}
foreach (CEventTable table in capture.Tables.Where(t => t.Rows.Count == 0))
{
	report.AppendLine($"| {table.Name} | 0 | 0 KB | 0% |");
}
report.AppendLine();
report.AppendLine($"- Strength losses told by the hook: {capture.LossesTold:N0}, kept as {capture.Tables.First(t => t.Name.StartsWith("strength lost")).Rows.Count:N0} monthly rows per unit and cause.");
report.AppendLine($"- Province changes of hands kept by the game itself (CProvinceHistory), by year: " +
	string.Join(", ", capture.ProvinceChanges.Select(p => $"{p.Key} {p.Value:N0}")));
report.AppendLine($"- Memory of the events unpacked at the end: {eventBytes / 1024.0 / 1024.0:0.0} MB (the process's whole managed heap {heap / 1024.0 / 1024.0:0} MB).");
report.AppendLine($"- Removal reasons, by the routine that removed the unit:");
var reasons = capture.Tables.First(t => t.Name == "unit removed").Rows.GroupBy(row => capture.Strings.Text(row[4]))
	.OrderByDescending(g => g.Count());
foreach (var reason in reasons)
{
	report.AppendLine($"  - {reason.Key}: {reason.Count():N0}");
}
File.WriteAllText(Path.Combine(outFolder, "capture-report.md"), report.ToString());
Console.WriteLine();
Console.Write(report.ToString());
Console.WriteLine($"the Lua: {luaReports.Count} reports");
return 0;
