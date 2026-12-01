using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenHOI3.Sim;
using OpenHOI3.Sim.Combat;
using OpenHOI3.Sim.Countries;
using OpenHOI3.Sim.Economy;
using OpenHOI3.Sim.Leaders;
using OpenHOI3.Sim.Units;
using OpenHOI3.Sim.Wars;

namespace OpenHOI3.HistoryCheck;

/// <summary>
/// What the history keeps of a game, captured as it is played back: it only reads the state - once an hour, at a day's
/// or a month's turn, and through the game's tool-only taps (<see cref="CGameState.UnitRemovedTrace"/>,
/// <see cref="CGameState.StrengthLostTrace"/>) and its display events (<see cref="CGameState.CombatConcluded"/>) - and
/// changes nothing, so the midnight hashes are a playback's without it. Each event type is a <see cref="CEventTable"/>.
/// The time it takes is counted apart (<see cref="Spent"/>).
/// </summary>
public sealed class CHistoryCapture
{
	private readonly CGameState _state;
	public CStrings Strings { get; } = new();
	public List<CEventTable> Tables { get; } = new();

	// Units.
	private readonly CEventTable _unitCreated, _unitRemoved, _subUnitMoved, _unitParent, _unitMoved, _unitLeader;
	private readonly CEventTable _lossesMonthly, _shipSunk, _unitMonthly;
	// Battles.
	private readonly CEventTable _battleStarted, _battleEnded, _battleUnit;
	// Leaders, wars, countries, map.
	private readonly CEventTable _leaderRank, _leaderTrait, _leaderLeft;
	private readonly CEventTable _warStarted, _warEnded, _warSide;
	private readonly CEventTable _minister, _law, _countryMonthly;
	private readonly CEventTable _frontMonthly, _frontProvince;

	/// <summary>Time spent capturing, apart from the game's own.</summary>
	public Stopwatch Spent { get; } = new();

	/// <summary>Every strength loss told by the hook, before it is summed a month: what a row each would cost.</summary>
	public long LossesTold { get; private set; }

	/// <summary>Province changes of hands the game itself keeps (CProvinceHistory), counted by year, not captured again.</summary>
	public SortedDictionary<int, long> ProvinceChanges { get; } = new();

	private readonly record struct UnitLook(long Owner, int Location, int Parent, int Leader, EUnitKind Kind);

	private Dictionary<int, UnitLook> _units = new();
	private Dictionary<int, UnitLook> _unitsNow = new();
	private Dictionary<int, int> _subUnits = new();
	private Dictionary<int, int> _subUnitsNow = new();
	private readonly HashSet<int> _removedTraced = new();
	private readonly Dictionary<(int Unit, ELossCause Cause), long> _monthLosses = new();
	private int _sunkSeen;

	/// <summary>A unit's figures in a battle, copied from its damage record as last seen.</summary>
	private readonly record struct Damage(long StrengthDealt, long StrengthTaken, long OrganisationDealt, long OrganisationTaken);

	private sealed class BattleLook
	{
		public long Number;
		public long Started;
		public readonly Dictionary<int, (int Side, long Owner, Damage? Damage)> Units = new();
		public long AttackerLeader, DefenderLeader;
	}

	private readonly Dictionary<CCombat, BattleLook> _battles = new(ReferenceEqualityComparer.Instance);
	private long _battleNumbers;

	private readonly Dictionary<int, (int Rank, int Traits, bool Active)> _leaders = new();
	private readonly List<(HashSet<string> Attackers, HashSet<string> Defenders, bool Ended)> _wars = new();
	private readonly Dictionary<(string Country, string Post), int> _ministers = new();
	private readonly Dictionary<(string Country, string Group), string> _laws = new();
	private readonly Dictionary<int, long> _provinceHistoryCounts = new();

	public CHistoryCapture(CGameState state)
	{
		_state = state;
		_unitCreated = Table("unit created", "unit $owner kind province $type parent");
		_unitRemoved = Table("unit removed", "unit $owner province $reason");
		_subUnitMoved = Table("brigade moved between units (merge, split, transfer)", "subunit from to");
		_unitParent = Table("unit moved under another headquarters", "unit from to");
		_unitMoved = Table("unit moved to a province", "unit province", isMove: true);
		_unitLeader = Table("unit's leader changed", "unit from to");
		_lossesMonthly = Table("strength lost by cause, a month per unit", "unit $owner cause strength");
		_shipSunk = Table("ship sunk", "subunit $owner $type by");
		_unitMonthly = Table("monthly snapshot per unit", "unit $owner strength province theatre front");
		_battleStarted = Table("battle started", "battle kind province");
		_battleEnded = Table("battle ended", "battle kind province $attackers $defenders attackerleader defenderleader attackerlost attackerlosses defenderlosses");
		_battleUnit = Table("unit in a battle", "battle unit $owner side strengthdealt strengthtaken orgdealt orgtaken");
		_leaderRank = Table("leader promoted or put in service", "leader from to");
		_leaderTrait = Table("leader gained a trait", "leader $trait");
		_leaderLeft = Table("leader left service (killed)", "leader $country");
		_warStarted = Table("war started", "war $name $attacker $defender");
		_warEnded = Table("war ended", "war");
		_warSide = Table("country joined or left a war", "war $country attacking joined");
		_minister = Table("minister changed", "$country $post minister");
		_law = Table("law changed", "$country $group $law");
		_countryMonthly = Table("monthly snapshot per country", "$country ic manpower supplies fuel money crudeoil metal energy rarematerials");
		_frontMonthly = Table("monthly snapshot per front", "$country theatre front $enemy hot provinces");
		_frontProvince = Table("monthly front line, a province a row", "$country theatre front province");

		state.UnitRemovedTrace = UnitRemoved;
		state.StrengthLostTrace = StrengthLost;
		state.CombatConcluded += (combat, _) => { Spent.Start(); LookAtBattle(combat); Spent.Stop(); };
	}

	private CEventTable Table(string name, string columns, bool isMove = false)
	{
		var table = new CEventTable(name, columns, isMove);
		Tables.Add(table);
		return table;
	}

	private long Hour => _state.TotalHours;

	private long Tag(CCountryTag? tag) => Strings.Of(tag?.Value);

	/// <summary>The game as it stands before the first hour, so that only what happens after is told.</summary>
	public void Begin()
	{
		Spent.Start();
		LookAtUnits(first: true);
		LookAtLeaders(first: true);
		LookAtWars(first: true);
		LookAtCountries(first: true);
		_sunkSeen = _state.SunkShips.Count;
		foreach (var province in _state.Provinces)
		{
			_provinceHistoryCounts[province.Id] = HandsChanges(province);
		}
		Spent.Stop();
	}

	/// <summary>After each hour played: what changed in it, and at a day's or a month's turn the day's and month's.</summary>
	public void AfterHour(bool dayTurned, bool monthTurned)
	{
		Spent.Start();
		LookAtUnits(first: false);
		LookAtBattles();
		LookAtWars(first: false);
		LookAtSunk();
		if (dayTurned)
		{
			LookAtLeaders(first: false);
			LookAtCountries(first: false);
			CountProvinceChanges();
		}
		if (monthTurned)
		{
			MonthlySnapshots();
		}
		Spent.Stop();
	}

	// ---- Units ------------------------------------------------------------------------------------------------------

	private void LookAtUnits(bool first)
	{
		_unitsNow.Clear();
		_subUnitsNow.Clear();
		foreach (CCountry country in _state.Countries)
		{
			foreach (CUnit unit in country.AllUnits())
			{
				var look = new UnitLook(Tag(unit.Owner), unit.Location, unit.Parent?.Id ?? 0, unit.Leader?.Id ?? 0, unit.Kind);
				_unitsNow[unit.Id] = look;
				foreach (CSubUnit subUnit in unit.SubUnits)
				{
					_subUnitsNow[subUnit.Id] = unit.Id;
				}
				if (first)
				{
					continue;
				}
				if (!_units.TryGetValue(unit.Id, out UnitLook before))
				{
					string type = unit.SubUnits.Count > 0 ? unit.SubUnits[0].Type.Key : unit.Kind.ToString();
					_unitCreated.Add(Hour, unit.Id, look.Owner, (long)unit.Kind, unit.Location, Strings.Of(type), look.Parent);
					continue;
				}
				if (before.Location != look.Location)
				{
					_unitMoved.Add(Hour, unit.Id, look.Location);
				}
				if (before.Parent != look.Parent)
				{
					_unitParent.Add(Hour, unit.Id, before.Parent, look.Parent);
				}
				if (before.Leader != look.Leader)
				{
					_unitLeader.Add(Hour, unit.Id, before.Leader, look.Leader);
				}
			}
		}
		if (!first)
		{
			// Gone without the removal tap telling it: none is expected - every way out of the game goes through it.
			foreach ((int id, UnitLook look) in _units)
			{
				if (!_unitsNow.ContainsKey(id) && !_removedTraced.Remove(id))
				{
					_unitRemoved.Add(Hour, id, look.Owner, look.Location, Strings.Of("(gone, not told)"));
				}
			}
			foreach ((int subUnit, int unit) in _subUnitsNow)
			{
				if (_subUnits.TryGetValue(subUnit, out int before) && before != unit)
				{
					_subUnitMoved.Add(Hour, subUnit, before, unit);
				}
			}
		}
		(_units, _unitsNow) = (_unitsNow, _units);
		(_subUnits, _subUnitsNow) = (_subUnitsNow, _subUnits);
	}

	/// <summary>
	/// The removal tap: the unit as it goes, and why - the first routine of the game's own on the way here that is not
	/// the removal itself, read off the stack, as the callers each know the reason and none passes it.
	/// </summary>
	private void UnitRemoved(CUnit unit)
	{
		Spent.Start();
		if (_units.ContainsKey(unit.Id))
		{
			_removedTraced.Add(unit.Id);
		}
		_unitRemoved.Add(Hour, unit.Id, Tag(unit.Owner), unit.Location, Strings.Of(RemovalReason()));
		Spent.Stop();
	}

	private static readonly string[] RemovalMachinery =
	{
		"CHistoryCapture", "CCombatRetreat.RemoveFromGame", "CPendingUnitRemovals", "CGameState",
	};

	private static string RemovalReason()
	{
		foreach (StackFrame frame in new StackTrace(false).GetFrames())
		{
			if (frame.GetMethod() is not { DeclaringType: { } type } method || type.Namespace?.StartsWith("OpenHOI3.Sim") != true)
			{
				continue;
			}
			string name = (type.DeclaringType ?? type).Name + "." + method.Name;
			if (!RemovalMachinery.Any(machinery => name.StartsWith(machinery, StringComparison.Ordinal)))
			{
				return name;
			}
		}
		return "(unknown)";
	}

	private void StrengthLost(CSubUnit subUnit, long strength, ELossCause cause)
	{
		Spent.Start();
		LossesTold++;
		int unit = subUnit.Unit?.Id ?? 0;
		_monthLosses[(unit, cause)] = _monthLosses.GetValueOrDefault((unit, cause)) + strength;
		Spent.Stop();
	}

	private void LookAtSunk()
	{
		for (; _sunkSeen < _state.SunkShips.Count; _sunkSeen++)
		{
			CSunkShip sunk = _state.SunkShips[_sunkSeen];
			_shipSunk.Add(Hour, sunk.Ship.Id, Tag(sunk.Owner), Strings.Of(sunk.Ship.Type.Key), sunk.Ship.SunkById);
		}
	}

	// ---- Battles ----------------------------------------------------------------------------------------------------

	private void LookAtBattles()
	{
		foreach (CCombat combat in _state.Combats)
		{
			LookAtBattle(combat);
		}
		// A battle no longer in the list has ended: told with what was last seen of it.
		List<CCombat>? ended = null;
		foreach (CCombat combat in _battles.Keys)
		{
			if (!_state.Combats.Contains(combat))
			{
				(ended ??= new()).Add(combat);
			}
		}
		if (ended is null)
		{
			return;
		}
		foreach (CCombat combat in ended)
		{
			BattleLook look = _battles[combat];
			_battles.Remove(combat);
			long attackers = Strings.Of(string.Join(",", combat.Attacker.Countries.Select(tag => tag.Value)));
			long defenders = Strings.Of(string.Join(",", combat.Defender.Countries.Select(tag => tag.Value)));
			_battleEnded.Add(Hour, look.Number, (long)combat.Kind, combat.Province, attackers, defenders,
				look.AttackerLeader, look.DefenderLeader, combat.AttackerLost ? 1 : 0, combat.Attacker.Losses.Raw, combat.Defender.Losses.Raw);
			foreach ((int unit, (int side, long owner, Damage? damage)) in look.Units)
			{
				_battleUnit.Add(Hour, look.Number, unit, owner, side, damage?.StrengthDealt ?? 0, damage?.StrengthTaken ?? 0,
					damage?.OrganisationDealt ?? 0, damage?.OrganisationTaken ?? 0);
			}
		}
	}

	/// <summary>A battle as it stands: its units, their damage so far and each side's leader - kept from hour to hour.</summary>
	private void LookAtBattle(CCombat combat)
	{
		if (!_battles.TryGetValue(combat, out BattleLook? look))
		{
			look = new BattleLook { Number = ++_battleNumbers, Started = Hour };
			_battles[combat] = look;
			_battleStarted.Add(Hour, look.Number, (long)combat.Kind, combat.Province);
		}
		LookAtSide(combat.Attacker, 0, look);
		LookAtSide(combat.Defender, 1, look);
		if (CCombatLeaders.HighestRanked(combat.Attacker) is { } attacking)
		{
			look.AttackerLeader = attacking.Id;
		}
		if (CCombatLeaders.HighestRanked(combat.Defender) is { } defending)
		{
			look.DefenderLeader = defending.Id;
		}
	}

	private void LookAtSide(CCombatSide side, int number, BattleLook look)
	{
		foreach (CUnit unit in side.Units)
		{
			// The damage record is the unit's while it is in the battle, and forgotten as it leaves: its figures are
			// copied each hour, so a unit that leaves keeps those of its last hour seen.
			Damage? damage = unit.BattleDamage is { } now && now.Combat == side.Combat
				? new Damage(now.StrengthDealt, now.StrengthTaken, now.OrganisationDealt, now.OrganisationTaken)
				: look.Units.TryGetValue(unit.Id, out var seen) ? seen.Damage : null;
			look.Units[unit.Id] = (number, Tag(unit.Owner), damage);
		}
	}

	// ---- Leaders, wars, countries -----------------------------------------------------------------------------------

	private void LookAtLeaders(bool first)
	{
		var active = new HashSet<int>();
		foreach (CCountry country in _state.Countries)
		{
			foreach (CLeader leader in country.ActiveLeaders)
			{
				active.Add(leader.Id);
			}
		}
		foreach (CLeader leader in _state.Leaders.Values)
		{
			var now = (leader.Rank, leader.Traits.Count, active.Contains(leader.Id));
			if (!first && _leaders.TryGetValue(leader.Id, out var before))
			{
				if (before.Rank != now.Rank)
				{
					_leaderRank.Add(Hour, leader.Id, before.Rank, now.Rank);
				}
				for (int i = before.Traits; i < now.Count; i++)
				{
					_leaderTrait.Add(Hour, leader.Id, Strings.Of(leader.Traits[i].Key));
				}
				if (before.Active && !now.Item3)
				{
					_leaderLeft.Add(Hour, leader.Id, Tag(leader.Country));
				}
			}
			_leaders[leader.Id] = now;
		}
	}

	private void LookAtWars(bool first)
	{
		for (int i = 0; i < _state.Wars.Count; i++)
		{
			CWar war = _state.Wars[i];
			if (i >= _wars.Count)
			{
				_wars.Add((new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), false));
				if (!first)
				{
					_warStarted.Add(Hour, i, Strings.Of(war.ToString()), Tag(war.Attackers.FirstOrDefault()),
						Tag(war.Defenders.FirstOrDefault()));
				}
			}
			var (attackers, defenders, ended) = _wars[i];
			Sides(i, war.Attackers, attackers, attacking: true, first);
			Sides(i, war.Defenders, defenders, attacking: false, first);
			bool endedNow = war.Attackers.Count == 0 || war.Defenders.Count == 0;
			if (endedNow && !ended)
			{
				if (!first)
				{
					_warEnded.Add(Hour, i);
				}
				_wars[i] = (attackers, defenders, true);
			}
		}
	}

	private void Sides(int war, List<CCountryTag> now, HashSet<string> before, bool attacking, bool first)
	{
		foreach (CCountryTag tag in now)
		{
			if (before.Add(tag.Value) && !first)
			{
				_warSide.Add(Hour, war, Strings.Of(tag.Value), attacking ? 1 : 0, 1);
			}
		}
		if (before.Count > now.Count || before.Any(tag => !now.Any(other => other.Value == tag)))
		{
			foreach (string tag in before.Where(tag => !now.Any(other => other.Value == tag)).ToList())
			{
				before.Remove(tag);
				if (!first)
				{
					_warSide.Add(Hour, war, Strings.Of(tag), attacking ? 1 : 0, 0);
				}
			}
		}
	}

	private void LookAtCountries(bool first)
	{
		foreach (CCountry country in _state.Countries)
		{
			string tag = country.Tag.Value;
			foreach ((string post, CMinister minister) in country.Government)
			{
				if (_ministers.TryGetValue((tag, post), out int before) && before == minister.Id)
				{
					continue;
				}
				_ministers[(tag, post)] = minister.Id;
				if (!first)
				{
					_minister.Add(Hour, Strings.Of(tag), Strings.Of(post), minister.Id);
				}
			}
			foreach ((string group, CLaw law) in country.Laws)
			{
				if (_laws.TryGetValue((tag, group), out string? before) && before == law.Name)
				{
					continue;
				}
				_laws[(tag, group)] = law.Name;
				if (!first)
				{
					_law.Add(Hour, Strings.Of(tag), Strings.Of(group), Strings.Of(law.Name));
				}
			}
		}
	}

	private static long HandsChanges(Sim.Provinces.CProvince province)
	{
		long count = 0;
		foreach (var change in province.History)
		{
			if (change.Key is "controller" or "owner")
			{
				count++;
			}
		}
		return count;
	}

	private void CountProvinceChanges()
	{
		int year = _state.Date.Year;
		foreach (var province in _state.Provinces)
		{
			long now = HandsChanges(province);
			long before = _provinceHistoryCounts.GetValueOrDefault(province.Id);
			if (now != before)
			{
				// A change seen at a day's turn belongs to the day before, which a 1 January belongs to the year before.
				int of = _state.Date.Month == 1 && _state.Date.Day == 1 ? year - 1 : year;
				ProvinceChanges[of] = ProvinceChanges.GetValueOrDefault(of) + (now - before);
				_provinceHistoryCounts[province.Id] = now;
			}
		}
	}

	// ---- Monthly ----------------------------------------------------------------------------------------------------

	private void MonthlySnapshots()
	{
		foreach (((int unit, ELossCause cause), long strength) in _monthLosses)
		{
			long owner = _units.TryGetValue(unit, out UnitLook look) ? look.Owner : 0;
			_lossesMonthly.Add(Hour, unit, owner, (long)cause, strength);
		}
		_monthLosses.Clear();

		// Which front each province is on, for each country's units.
		var onFront = new Dictionary<(long Country, int Province), (int Theatre, int Front)>();
		foreach (var theatre in _state.Theatres.Values)
		{
			long country = Tag(theatre.Country);
			for (int front = 0; front < theatre.Fronts.Count; front++)
			{
				var line = theatre.Fronts[front];
				_frontMonthly.Add(Hour, country, theatre.Id, front, Tag(line.Enemy), line.IsHot ? 1 : 0, line.Provinces.Count);
				foreach (int province in line.Provinces)
				{
					_frontProvince.Add(Hour, country, theatre.Id, front, province);
					onFront.TryAdd((country, province), (theatre.Id, front));
				}
			}
		}
		foreach (CCountry country in _state.Countries)
		{
			long tag = Tag(country.Tag);
			foreach (CUnit unit in country.AllUnits())
			{
				long strength = 0;
				foreach (CSubUnit subUnit in unit.SubUnits)
				{
					strength += subUnit.Strength.Raw;
				}
				int theatre = _state.Province(unit.Location).TheatreId;
				int front = onFront.TryGetValue((tag, unit.Location), out var where) ? where.Front : -1;
				_unitMonthly.Add(Hour, unit.Id, tag, strength, unit.Location, theatre, front);
			}
			if (_state.Stockpile(country) is { } pool)
			{
				_countryMonthly.Add(Hour, tag, country.TotalIc, country.Manpower.Raw, pool[EGoods.Supplies].Raw, pool[EGoods.Fuel].Raw,
					pool[EGoods.Money].Raw, pool[EGoods.CrudeOil].Raw, pool[EGoods.Metal].Raw, pool[EGoods.Energy].Raw,
					pool[EGoods.RareMaterials].Raw);
			}
		}
	}

	/// <summary>What the captured events hold in memory unpacked: the rows, the texts and the trackers' entries.</summary>
	public long MemoryBytes()
	{
		long rows = Tables.Sum(table => table.MemoryBytes());
		(int count, long characters) = Strings.Size();
		return rows + count * (24L + 8) + characters * 2;
	}
}
