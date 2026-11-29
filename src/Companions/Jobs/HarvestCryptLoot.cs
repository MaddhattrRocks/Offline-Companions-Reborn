using System.Collections.Generic;
using UnityEngine;

namespace Companions;

// CR5 (John 11-28 23:34Z): in a crypt -
//  B1 "Kill the enemies, then the body piles, then work on that rooms muck piles": a body pile (Spawner_DraugrPile) drops
//     nothing, so the Ore job's scan never took it; in a dungeon it joins the piles (picked first in its room, CrPick).
//  B2 "Take everything as long as they wont go overweight": chests that no player built, in a cleared room - item by
//     item, only as many as keep it under its overweight line and fit in its bag.
//  B3 "Pick them up by pressing E like a player. Once a room has been cleared": the game's pick-up items (amber, coins
//     and the like) - the game's own E (PickableItem.Interact drops the item), then picked up by hand (Humanoid.Pickup).
//  B4 "They should enter into combat then work on clearing the room": the fights and the dungeon gate run before this.
// One companion per chest / item (the shared claim list); nearest first; one it can't walk to is skipped for now.
public partial class HarvestController
{
	private const string CrBodyPileName = "Spawner_DraugrPile";   // CR5 B1: the body pile (the name from John's log 886ed602)

	private readonly List<Component> _crSeen = new List<Component>();

	private readonly HashSet<int> _crSeenIds = new HashSet<int>();

	private readonly HashSet<int> _crBodyIds = new HashSet<int>();

	private readonly HashSet<int> _crNoHurtSaid = new HashSet<int>();

	private readonly HashSet<int> _crChestSaid = new HashSet<int>();   // CR6 C1: the chest line said once

	private Component _crLoot;        // the chest / pick-up item it is on (null = none)

	private int _crLootClaim;

	private bool _crLootOpen;         // the chest is open / the item's E pressed

	private float _crLootWait;        // the farm job's chest-opening wait (0.8 s)

	private Vector3 _crLootAt;

	private HashSet<int> _crLootBefore;

	private static int s_crItemMask = -1;

	private void CrScanStart()
	{
		_crSeen.Clear();
		_crSeenIds.Clear();
		_crBodyIds.Clear();
	}

	// a chest no player built (with something in it) or a pick-up item, seen by the scan
	private void CrSeeLoot(Collider col)
	{
		if (col == null)
		{
			return;
		}
		Component found = null;
		PickableItem pi = col.GetComponentInParent<PickableItem>();
		if (pi != null)
		{
			found = pi;
		}
		else
		{
			Container c = col.GetComponentInParent<Container>();
			if (c != null && c.GetComponentInParent<Character>() == null)
			{
				// CR6 C1 (John 11-28 23:54Z): any chest no player placed (the game's own flag) - wear and tear doesn't count
				Piece pc = c.GetComponentInParent<Piece>();
				bool placed = pc != null && pc.IsPlacedByPlayer();
				bool empty = c.GetInventory() == null || c.GetInventory().NrOfItems() == 0;
				if (_crChestSaid.Add(c.GetInstanceID()) && CompanionsPlugin.LogDetailed)
				{
					Log($"  Crypt chest \"{Utils.GetPrefabName(c.gameObject)}\" at {MHR_Mover.Fmt(c.transform.position)}: {(placed ? "placed by a player - left alone" : empty ? "empty" : "loot")} (CR6)");
				}
				if (!placed && !empty)
				{
					found = c;
				}
			}
		}
		if (found != null && _crSeenIds.Add(found.GetInstanceID()))
		{
			_crSeen.Add(found);
		}
	}

	// B1: a body pile its pickaxe can hurt (the game's damage check, as for every rock)
	private GameObject CrBodyPile(Collider col)
	{
		Destructible d = col != null ? col.GetComponentInParent<Destructible>() : null;
		if (d == null || Utils.GetPrefabName(d.gameObject) != CrBodyPileName)
		{
			return null;
		}
		if (!MHR_Drops.ToolHurts(d.gameObject, axe: false))
		{
			if (_crNoHurtSaid.Add(d.GetInstanceID()) && CompanionsPlugin.LogNormal)
			{
				LogInfo($"Crypt: the body pile at {MHR_Mover.Fmt(d.transform.position)} can't be hurt with a pickaxe - left alone (CR5)");
			}
			return null;
		}
		_crBodyIds.Add(d.gameObject.GetInstanceID());
		return d.gameObject;
	}

	private float CrRoomLeft()
	{
		return OverweightThreshold - GetCurrentWeight();
	}

	// does at least one of it fit (weight under the overweight line, room in the bag)?
	private bool CrLootFits(Component loot)
	{
		Inventory mine = _humanoid != null ? _humanoid.GetInventory() : null;
		if (mine == null)
		{
			return false;
		}
		if (loot is PickableItem pi)
		{
			if (pi.m_itemPrefab == null)
			{
				return false;
			}
			ItemDrop.ItemData d = pi.m_itemPrefab.m_itemData;
			int n = Mathf.Max(1, pi.m_stack);
			return d.m_shared.m_weight * n < CrRoomLeft() && mine.CanAddItem(pi.m_itemPrefab.gameObject, n);
		}
		if (loot is Container c && c.GetInventory() != null)
		{
			foreach (ItemDrop.ItemData it in c.GetInventory().GetAllItems())
			{
				if (it != null && it.GetNonStackedWeight() < CrRoomLeft() && mine.CanAddItem(it, 1))
				{
					return true;
				}
			}
		}
		return false;
	}

	// the nearest loot in a cleared room it can walk to (false = none)
	private bool CrStartLoot(CrRoute rt, Room[] rooms)
	{
		if (_crLoot != null || rt == null || rt.Cleared.Count == 0)
		{
			return false;
		}
		Vector3 me = base.transform.position;
		_crSeen.Sort((a, b) => (a == null ? float.MaxValue : Vector3.Distance(me, a.transform.position)).CompareTo(b == null ? float.MaxValue : Vector3.Distance(me, b.transform.position)));
		foreach (Component l in _crSeen)
		{
			if (l == null || !l.gameObject.activeInHierarchy)
			{
				continue;
			}
			int id = l.GetInstanceID();
			if (s_claimedTargets.Contains(id) || _blacklist.ContainsKey(id))
			{
				continue;
			}
			Room r = CrRoomAt(rooms, l.transform.position);
			if (r == null || !rt.Cleared.Contains(r) || !CrLootFits(l))
			{
				continue;
			}
			bool ok = MHR_Mover.Reachable(me, NearestOfVein(l.gameObject, me), CrReachNear);
			if (CompanionsPlugin.LogDetailed) Log($"  Crypt loot: {CrLootName(l)} at {MHR_Mover.Fmt(l.transform.position)} in \"{r.name}\" - {(ok ? "can walk to it" : "can't walk to it, skipped for now")} (CR5)");
			if (!ok)
			{
				continue;
			}
			_crLoot = l;
			_crLootClaim = id;
			s_claimedTargets.Add(id);
			_crLootOpen = false;
			_crLootWait = 0f;
			_crLootAt = l.transform.position;
			_crLootBefore = null;
			if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: room \"{r.name}\" is cleared - {(l is Container ? "looting" : "picking up")} {CrLootName(l)} at {MHR_Mover.Fmt(l.transform.position)} (CR5)");
			return true;
		}
		return false;
	}

	private static string CrLootName(Component l)
	{
		if (l is PickableItem pi)
		{
			return pi.m_itemPrefab != null ? "\"" + pi.m_itemPrefab.m_itemData.m_shared.m_name + "\"" : "an item";
		}
		return "the chest \"" + Utils.GetPrefabName(l.gameObject) + "\"";
	}

	private void CrLootEnd(string why, bool skip)
	{
		if (_crLoot is Container c && _crLootOpen)
		{
			MHR_Chests.Close(c);
		}
		if (skip && _crLootClaim != 0)
		{
			_blacklist[_crLootClaim] = Time.time;
		}
		if (_crLootClaim != 0)
		{
			s_claimedTargets.Remove(_crLootClaim);
		}
		if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: loot at {MHR_Mover.Fmt(_crLootAt)} - {why} (CR5)");
		_crLoot = null;
		_crLootClaim = 0;
		_crLootOpen = false;
		_crLootBefore = null;
		_ai?.StopMoving();
	}

	// true = it is on its loot this frame
	private bool CrLootTick()
	{
		if (_crLootClaim == 0)
		{
			return false;
		}
		if (!InDungeonAt(base.transform.position))
		{
			CrLootEnd("left the dungeon", skip: false);
			return false;
		}
		// B3: the item's E was pressed - the item it dropped, picked up by hand (like a player)
		if (_crLootOpen && !(_crLoot is Container))
		{
			if (_crLoot != null && _crLoot.gameObject.activeInHierarchy)
			{
				CrLootEnd("the item is still there after pressing E", skip: true);
				return true;
			}
			ItemDrop drop = CrNewDrop();
			if (drop != null && _humanoid != null && _humanoid.Pickup(drop.gameObject, autoequip: false, autoPickupDelay: false))
			{
				CrLootEnd("picked up \"" + drop.m_itemData.m_shared.m_name + "\" x" + drop.m_itemData.m_stack, skip: false);
			}
			else
			{
				CrLootEnd("the item it dropped couldn't be picked up", skip: false);
			}
			return true;
		}
		if (_crLoot == null || !_crLoot.gameObject.activeInHierarchy)
		{
			CrLootEnd("gone", skip: false);
			return false;
		}
		Vector3 near = NearestOfVein(_crLoot.gameObject, base.transform.position);
		// L3: in reach = the mover's own arrival test (flat reach and within 1.5 m height).
		Vector3 me = base.transform.position;
		if (CrFlat(me, near) > CrReachNear || Mathf.Abs(me.y - near.y) > 1.5f)
		{
			MHR_Mover.Go(_ai, Time.deltaTime, near, CrReachNear, false, "Loot");
			// L4: also end when the mover is stuck (gave up or no headway).
			if (MHR_Mover.GaveUp(_ai) || MHR_Mover.Stuck(_ai))
			{
				CrLootEnd("can't get to it", skip: true);
			}
			return true;
		}
		_ai.StopMoving();
		_ai.LookAtPoint(_crLoot.transform.position);
		if (_crLoot is PickableItem pi)
		{
			if (!CrLootFits(pi))
			{
				CrLootEnd("it would go over its weight", skip: true);
				return true;
			}
			_crLootBefore = MHR_Loot.ItemsAround(pi.transform.position);
			GetComponent<ZSyncAnimation>()?.SetTrigger("interact");
			pi.Interact(_humanoid, repeat: false, alt: false);
			_crLootOpen = true;
			return true;
		}
		Container c = (Container)_crLoot;
		if (!_crLootOpen)
		{
			if (!MHR_Chests.Open(c))
			{
				CrLootEnd("someone has the chest open", skip: true);
				return true;
			}
			GetComponent<ZSyncAnimation>()?.SetTrigger("interact");
			_crLootOpen = true;
			_crLootWait = 0.8f;
			return true;
		}
		_crLootWait -= Time.deltaTime;
		if (_crLootWait > 0f)
		{
			return true;
		}
		Inventory from = c.GetInventory();
		Inventory mine = _humanoid?.GetInventory();
		int took = 0;
		if (from != null && mine != null)
		{
			List<ItemDrop.ItemData> items = new List<ItemDrop.ItemData>(from.GetAllItems());
			foreach (ItemDrop.ItemData it in items)
			{
				if (it == null || it.m_dropPrefab == null)
				{
					continue;
				}
				float one = it.GetNonStackedWeight();
				int n = it.m_stack;
				while (n > 0 && (one * n >= CrRoomLeft() || !mine.CanAddItem(it, n)))
				{
					n--;
				}
				if (n <= 0)
				{
					continue;
				}
				string name = it.m_shared.m_name;
				if (n == it.m_stack)
				{
					mine.MoveItemToThis(from, it);
				}
				else
				{
					// a part of the stack (the farm job's way: as many as fit)
					from.RemoveItem(it, n);
					mine.AddItem(it.m_dropPrefab.name, n, it.m_quality, it.m_variant, 0L, "", cheated: false);
				}
				took += n;
				if (CompanionsPlugin.LogDetailed) Log($"  took \"{name}\" x{n} (CR5)");
			}
		}
		bool left = from != null && from.NrOfItems() > 0;
		CrLootEnd($"took {took} item(s) from the chest" + (left ? " - the rest won't fit (over its weight or no room)" : ""), skip: left);
		return true;
	}

	// the item a pick-up item just dropped (lying near it, not there before the E)
	private ItemDrop CrNewDrop()
	{
		if (s_crItemMask == -1)
		{
			s_crItemMask = LayerMask.GetMask("item");
		}
		ItemDrop best = null;
		float bd = float.MaxValue;
		foreach (Collider col in Physics.OverlapSphere(_crLootAt, CrReachNear, s_crItemMask))
		{
			ItemDrop d = col != null ? col.GetComponentInParent<ItemDrop>() : null;
			if (d == null || (_crLootBefore != null && _crLootBefore.Contains(d.GetInstanceID())))
			{
				continue;
			}
			float dist = Vector3.Distance(d.transform.position, _crLootAt);
			if (dist < bd)
			{
				bd = dist;
				best = d;
			}
		}
		return best;
	}
}
