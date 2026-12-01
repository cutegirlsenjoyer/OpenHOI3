using System;
using System.Collections.Generic;
using OpenHOI3.Sim.Combat;
using OpenHOI3.Sim.Countries;
using OpenHOI3.Sim.Supply;
using OpenHOI3.Sim.Units;
using OpenHOI3.Sim.Modifiers;

namespace OpenHOI3.Sim.Transport;

/// <summary>
/// Land units carried by a fleet: how much a fleet carries, who may come aboard, getting off, too much aboard, and
/// what a sea battle lays on the passengers. See <c>docs/mechanics/transport.md</c>, sections 1 to 6.
/// </summary>
public static class CTransport
{
	/// <summary>The key of <c>CSubUnitType.TransportWeight</c>, asked every hour (<see cref="CModifierKey"/>).</summary>
	private static readonly CModifierKey TransportWeightKey = CModifierKey.Of(CSubUnitType.TransportWeight);

	/// <summary>The key of <c>TransportCapability</c>, asked every hour (<see cref="CModifierKey"/>).</summary>
	private static readonly CModifierKey TransportCapabilityKey = CModifierKey.Of(TransportCapability);

	public const string TransportCapability = "transport_capability";

	private const long Scale = CFixedPoint.Scale;

	/// <summary>What a unit weighs aboard: its own brigades' <c>transport_weight</c>, cut to a whole number.</summary>
	public static long Weight(CUnit unit)
	{
		long sum = 0;
		foreach (CSubUnit subUnit in unit.SubUnits)
		{
			sum += subUnit.Stats[TransportWeightKey].Raw;
		}
		return sum / Scale;
	}

	/// <summary>What a fleet has aboard: its passengers' weights, each cut on its own.</summary>
	public static long Load(CUnit fleet)
	{
		long load = 0;
		foreach (CUnit passenger in fleet.Passengers)
		{
			load += Weight(passenger);
		}
		return load;
	}

	/// <summary>What a fleet - or a transport plane - can carry: its ships' <c>transport_capability</c>, cut.</summary>
	public static long Capacity(CUnit carrier)
	{
		long sum = 0;
		foreach (CSubUnit subUnit in carrier.SubUnits)
		{
			sum += subUnit.Stats[TransportCapabilityKey].Raw;
		}
		return sum / Scale;
	}

	/// <summary>
	/// Whether a fleet may take a land unit aboard: one owner, the fleet in no battle, going nowhere and not falling
	/// back, and room for the unit's weight. An ally's fleet never carries.
	/// </summary>
	public static bool CanCarry(CUnit fleet, CUnit unit)
	{
		return fleet.Kind == EUnitKind.Navy && Movement.CMovementRules.IsLandUnit(unit)
			&& !fleet.IsRemoved && !unit.IsRemoved && fleet.Owner == unit.Owner
			&& !fleet.IsFighting && !fleet.IsMoving && !fleet.IsRetreating
			&& Weight(unit) + Load(fleet) <= Capacity(fleet);
	}

	/// <summary>
	/// The fleet a land unit marching into a sea province boards: the first there, in the order the province lists its
	/// units, that may take it aboard. Null for none.
	/// </summary>
	public static CUnit? FleetToBoard(CGameState state, CUnit unit, Provinces.CProvince sea)
	{
		foreach (CUnit other in state.UnitsIn(sea.Id))
		{
			if (CanCarry(other, unit))
			{
				return other;
			}
		}
		return null;
	}

	/// <summary>A passenger going nowhere: it fights no one, is fought by no one, takes no province and holds none.</summary>
	public static bool IsIdlePassenger(CUnit unit)
	{
		return unit.Transport is not null && !unit.IsMoving;
	}

	/// <summary>
	/// Puts a land unit aboard a fleet, at the end of its list. Its dig-in goes; where it is, its path and its place in
	/// the order of battle are left alone.
	/// </summary>
	public static void Board(CUnit fleet, CUnit unit)
	{
		unit.Transport = fleet;
		unit.DigIn = CFixedPoint.Zero;
		if (!fleet.Passengers.Contains(unit))
		{
			fleet.Passengers.Add(unit);
		}
	}

	/// <summary>
	/// A passenger gets off where it stands. Its dig-in goes; with <paramref name="bringSupplies"/> it brings its days
	/// of supplies into the province it stands in, out of <paramref name="from"/>'s pool where that is land or else the
	/// stockpile; it leaves the fleet's list, and looks for a battle where it stands.
	/// </summary>
	/// <param name="from">Where the days come from: the unit's previous province, or the sea on a landing.</param>
	/// <param name="ashore">
	/// Where it comes ashore, for the fleet's agent: the province it is about to step into, where it has not moved yet;
	/// with none given, where it stands.
	/// </param>
	public static void GetOff(CGameState state, CUnit unit, bool bringSupplies, int from, int ashore = 0)
	{
		if (unit.Transport is not { } fleet)
		{
			return;
		}
		// The fleet's agent is told before the unit is off it (moving.md, section 15).
		Agents.CSealiftArrival.OnUnloaded(state, fleet, unit, ashore > 0 ? ashore : unit.Location);
		unit.Transport = null;
		unit.DigIn = CFixedPoint.Zero;
		if (bringSupplies && state.Country(unit.Owner) is { } owner)
		{
			CSupplyCarry.Bring(state, owner, unit, from, unit.Location, fromStockpile: true);
		}
		fleet.Passengers.Remove(unit);
		CCombats.CheckForCombat(state, unit, unit.Location);
	}

	/// <summary>Every passenger off where the fleet is, as the transport mission puts them off: bringing nothing.</summary>
	public static void PutAllOff(CGameState state, CUnit fleet)
	{
		foreach (CUnit passenger in new List<CUnit>(fleet.Passengers))
		{
			GetOff(state, passenger, bringSupplies: false, passenger.Previous);
		}
	}

	/// <summary>
	/// Too much aboard: while the load is more than the fleet can carry, a passenger in port is put off where it is,
	/// and one at sea loses its first brigade - a unit with none left is gone - and the load is measured again.
	/// </summary>
	public static void CheckOverload(CGameState state, CUnit fleet)
	{
		while (fleet.Passengers.Count > 0 && Load(fleet) > Capacity(fleet))
		{
			bool measureAgain = false;
			foreach (CUnit passenger in new List<CUnit>(fleet.Passengers))
			{
				if (passenger.IsRemoved)
				{
					fleet.Passengers.Remove(passenger);
					continue;
				}
				if (!state.Province(passenger.Location).IsSea)
				{
					GetOff(state, passenger, bringSupplies: false, passenger.Previous);
					continue;
				}
				if (passenger.SubUnits.Count > 0)
				{
					CSubUnit first = passenger.SubUnits[0];
					passenger.SubUnits.RemoveAt(0);
					first.Unit = null;
					if (passenger.SubUnits.Count == 0)
					{
						Remove(state, passenger);
					}
					measureAgain = true;
					break;
				}
			}
			if (!measureAgain)
			{
				return;
			}
		}
	}

	/// <summary>The test asked of every fleet that has passengers: each hour, each day.</summary>
	public static void CheckEveryOverload(CGameState state)
	{
		foreach (CCountry country in state.Countries)
		{
			foreach (CUnit unit in new List<CUnit>(country.AllUnits()))
			{
				if (unit.Kind == EUnitKind.Navy && unit.Passengers.Count > 0 && !unit.IsRemoved)
				{
					CheckOverload(state, unit);
				}
			}
		}
	}

	/// <summary>
	/// What a carrier's transports have noted against them laid on every brigade aboard, before the carrier's own notes
	/// are taken off it: the notes of its sub units of a <c>transport</c> type summed, each brigade given a share - of
	/// the organisation notes <c>* 1000 / (n * 2000)</c>, of the strength notes <c>* 1000 / (n * 1000)</c>, n the
	/// brigades aboard - and settled at once as any brigade's notes are, a hundredth of each and neither more than it
	/// has, with no test of whether a passenger breaks. A fleet's transport ships and an air unit's transport wings alike,
	/// in every kind of battle and under a nuclear bomb, which has no side: a side is told what the player's lose.
	/// See <c>docs/mechanics/transport.md</c>, section 6.
	/// </summary>
	public static void LayCarriedDamage(CGameState state, CUnit carrier, CCombatSide? side = null)
	{
		if (carrier.Passengers.Count == 0)
		{
			return;
		}
		long strengthNotes = 0;
		long organisationNotes = 0;
		foreach (CSubUnit part in carrier.SubUnits)
		{
			if (CShipCensus.IsTransport(part))
			{
				strengthNotes += part.PendingStrengthDamage;
				organisationNotes += part.PendingOrganisationDamage;
			}
		}
		if (strengthNotes <= 0 && organisationNotes <= 0)
		{
			return;
		}
		long brigades = 0;
		foreach (CUnit passenger in carrier.Passengers)
		{
			brigades += passenger.SubUnits.Count;
		}
		if (brigades == 0)
		{
			return;
		}
		long organisation = organisationNotes * Scale / (brigades * 2 * Scale);
		long strength = strengthNotes * Scale / (brigades * Scale);
		foreach (CUnit passenger in carrier.Passengers)
		{
			foreach (CSubUnit brigade in passenger.SubUnits)
			{
				brigade.PendingOrganisationDamage += organisation;
				brigade.PendingStrengthDamage += strength;
				if (side is not null)
				{
					StrategicWarfare.CWarfareTally.Passenger(state, side, brigade, CCombatDamage.StrengthToBeTaken(brigade));
				}
				Units.CStrengthTrace.Lost(state, brigade, CCombatDamage.StrengthToBeTaken(brigade), Units.ELossCause.Transport);
				CCombatDamage.Settle(brigade);
			}
		}
	}

	/// <summary>A fleet - or an air unit - leaving the game takes its passengers with it.</summary>
	public static void RemovePassengers(CGameState state, CUnit carrier)
	{
		foreach (CUnit passenger in new List<CUnit>(carrier.Passengers))
		{
			Remove(state, passenger);
		}
		carrier.Passengers.Clear();
	}

	private static void Remove(CGameState state, CUnit passenger)
	{
		CCombatRetreat.RemoveFromGame(state, passenger);
	}

	/// <summary>
	/// A fleet entering a province brings its passengers: each leaves any battle it was in and enters with it. Where the
	/// fleet ends its path in a land province - a port - each gets off first, bringing its days of supplies into the
	/// province it is leaving; enters the port as a land unit entering land does, bringing them again; and looks for a
	/// battle there.
	/// </summary>
	public static void Follow(CGameState state, CUnit fleet, int province)
	{
		bool arrivedInPort = !state.Province(province).IsSea && !fleet.IsMoving;
		foreach (CUnit passenger in new List<CUnit>(fleet.Passengers))
		{
			CCombats.LeaveAll(state, passenger);
			if (arrivedInPort)
			{
				GetOff(state, passenger, bringSupplies: true, passenger.Previous);
				if (state.Country(passenger.Owner) is { } owner)
				{
					CSupplyCarry.Bring(state, owner, passenger, passenger.Previous, province);
				}
			}
			state.Positions.Move(passenger, passenger.Location, province);
			passenger.Location = province;
			if (arrivedInPort)
			{
				CCombats.CheckForCombat(state, passenger, province);
			}
		}
	}
}
