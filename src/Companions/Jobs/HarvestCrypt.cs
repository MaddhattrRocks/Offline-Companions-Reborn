using System.Collections.Generic;
using UnityEngine;

namespace Companions;

// CR2 (John 11-28 22:50Z / 22:52Z): muck piles in a dungeon, left-first, room by room - "always do the scrap pile to the
// left. Then clear that room and go to the left most pile into the next room, and so on ... By going one direction,
// always left we are unlikely to get lost."
//  - One route per dungeon, shared by every companion in it: the current room, the point they came in at and the way
//    they faced coming in. Start: the room the entrance door is in, from the door, facing into that room.
//  - (CR3 below: piles measured by their nearest point, reachable only) 1: the current room's own piles, the left-most first (the biggest turn to the left from the way they came in,
//    measured from where they came in). 2: then the current room's doorway piles (within 2 m of one of its doorways) and
//    the piles in the rooms next to it (a doorway within 1 m of one of its own), left-most first.
//  - A pile from 2 is broken (nothing of it left at its place - a cracked pile carries on as the rock at the same spot):
//    the route moves on - the room past it, in at that doorway, facing from the old room toward that doorway.
//  - Nothing in 1 or 2, or no rooms the game can find: the nearest pile as before; the route moves to its room.
// CR1 (John 11-28 22:52Z: "We have to clear the muck pile to get to the enemies"): an enemy only counts as unsafe if the
// game's pathfinder finds a full walking route from it to the companion (kept 1 s per enemy).
public partial class HarvestController
{
	private const float CrDoorNear = 2f;    // CR2 (NEW): a pile this close (flat) to a doorway of the room is a doorway pile
	private const float CrJoinNear = 1f;    // CR2 (NEW): two rooms whose doorways are this close are next to each other
	private const float CrPathKeep = 1f;    // CR1 (NEW): an enemy's route result is kept this long

	private sealed class CrRoute
	{
		public Room Room;
		public Vector3 In;
		public Vector3 Face;
		public readonly List<CrNext> Pending = new List<CrNext>();
		public readonly HashSet<int> Said = new HashSet<int>();
		public readonly HashSet<Room> Cleared = new HashSet<Room>();   // CR5: rooms with no body / muck piles left
	}

	private sealed class CrNext
	{
		public GameObject Pile;
		public Vector3 At;
		public Room Room;
		public Vector3 In;
		public Vector3 Face;
	}

	private static readonly Dictionary<int, CrRoute> s_crRoutes = new Dictionary<int, CrRoute>();

	private readonly Dictionary<int, KeyValuePair<float, bool>> _crPath = new Dictionary<int, KeyValuePair<float, bool>>();

	private readonly HashSet<int> _crIgnoredSaid = new HashSet<int>();

	private bool _crWaitSaid;   // CR4: the "waiting" line said for this wait

	// CR1: can this enemy walk to the companion (the game's pathfinder, a full route)?
	private bool CrEnemyReaches(Character c)
	{
		if (Pathfinding.instance == null)
		{
			return true;
		}
		int id = c.GetInstanceID();
		if (_crPath.TryGetValue(id, out KeyValuePair<float, bool> kv) && Time.time - kv.Key < CrPathKeep)
		{
			return kv.Value;
		}
		bool ok = Pathfinding.instance.HavePath(c.transform.position, base.transform.position, Pathfinding.AgentType.Humanoid);
		_crPath[id] = new KeyValuePair<float, bool>(Time.time, ok);
		if (!ok && _crIgnoredSaid.Add(id) && CompanionsPlugin.LogNormal)
		{
			LogInfo($"\"{c.m_name}\" at {MHR_Mover.Fmt(c.transform.position)} ({Vector3.Distance(c.transform.position, base.transform.position):F0} m) ignored: no way to get here (CR1)");
		}
		if (ok)
		{
			_crIgnoredSaid.Remove(id);
		}
		return ok;
	}

	// CR2: the dungeon it is in (the nearest dungeon generator - its rooms are its children)
	private DungeonGenerator CrDungeon()
	{
		DungeonGenerator best = null;
		float bd = float.MaxValue;
		foreach (DungeonGenerator g in Object.FindObjectsByType<DungeonGenerator>(FindObjectsSortMode.None))
		{
			if (g == null)
			{
				continue;
			}
			float d = Vector3.Distance(g.transform.position, base.transform.position);
			if (d < bd)
			{
				bd = d;
				best = g;
			}
		}
		return best;
	}

	private static bool CrInRoom(Room r, Vector3 p)
	{
		if (r == null)
		{
			return false;
		}
		Vector3 l = Quaternion.Inverse(r.transform.rotation) * (p - r.transform.position);
		return Mathf.Abs(l.x) <= r.m_size.x * 0.5f && Mathf.Abs(l.z) <= r.m_size.z * 0.5f && Mathf.Abs(l.y) <= r.m_size.y;
	}

	private static Room CrRoomAt(Room[] rooms, Vector3 p)
	{
		Room best = null;
		float bd = float.MaxValue;
		foreach (Room r in rooms)
		{
			if (r != null && CrInRoom(r, p))
			{
				float d = Vector3.Distance(r.transform.position, p);
				if (d < bd)
				{
					bd = d;
					best = r;
				}
			}
		}
		return best;
	}

	private static float CrFlat(Vector3 a, Vector3 b)
	{
		a.y = 0f;
		b.y = 0f;
		return Vector3.Distance(a, b);
	}

	// the rooms next to r: a doorway within CrJoinNear of one of r's; door = r's doorway to it
	private static List<KeyValuePair<Room, Vector3>> CrNextRooms(Room r, Room[] rooms)
	{
		List<KeyValuePair<Room, Vector3>> list = new List<KeyValuePair<Room, Vector3>>();
		RoomConnection[] mine = r.GetConnections();
		foreach (Room o in rooms)
		{
			if (o == null || o == r)
			{
				continue;
			}
			foreach (RoomConnection oc in o.GetConnections())
			{
				bool hit = false;
				foreach (RoomConnection mc in mine)
				{
					if (oc != null && mc != null && Vector3.Distance(oc.transform.position, mc.transform.position) <= CrJoinNear)
					{
						list.Add(new KeyValuePair<Room, Vector3>(o, mc.transform.position));
						hit = true;
						break;
					}
				}
				if (hit)
				{
					break;
				}
			}
		}
		return list;
	}

	// the left turn of p from `face`, standing at `from` (degrees, + = left)
	private static float CrLeft(Vector3 from, Vector3 face, Vector3 p)
	{
		Vector3 d = p - from;
		d.y = 0f;
		face.y = 0f;
		if (d.sqrMagnitude < 0.01f || face.sqrMagnitude < 0.0001f)
		{
			return 0f;
		}
		return -Vector3.SignedAngle(face, d, Vector3.up);   // Unity: + = clockwise (right) seen from above
	}

	// is anything of the pile left at its place (a cracked pile carries on as the rock there)?
	// P1: a pile finished with the rest under the floor counts as gone (the route goes on into the room past it)
	private static bool CrPileLeftAt(GameObject pile, Vector3 at)
	{
		GameObject g = CrLiveAt(pile, at);
		return g != null && !CrDone(g);
	}

	// the pile, or what carries on at its place (a cracked pile carries on as the rock there); null = nothing left
	private static GameObject CrLiveAt(GameObject pile, Vector3 at)
	{
		if (pile != null && pile.activeInHierarchy)
		{
			return pile;
		}
		foreach (Collider c in Physics.OverlapSphere(at, 1f, -1, QueryTriggerInteraction.Ignore))
		{
			if (c == null)
			{
				continue;
			}
			Component rock = (Component)c.GetComponentInParent<MineRock5>() ?? (Component)c.GetComponentInParent<MineRock>() ?? c.GetComponentInParent<Destructible>();
			if (rock != null && rock.gameObject.activeInHierarchy && Vector3.Distance(rock.transform.position, at) <= 0.5f)
			{
				return rock.gameObject;
			}
		}
		return null;
	}

	// CR2: the pile to take from the scan's candidates (null = the scan's own nearest pick stands)
	private GameObject CrPick(List<GameObject> cands, out bool wait)
	{
		wait = false;
		DungeonGenerator dg = CrDungeon();
		if (dg == null)
		{
			return null;
		}
		Room[] rooms = dg.GetComponentsInChildren<Room>();
		if (rooms == null || rooms.Length == 0)
		{
			return null;
		}
		// (John 11-28 23:03Z: "we go back and forth to gather all the ore") kept for the game session, by the dungeon's
		// place, so trips out and back (and the dungeon loading again) carry on the same route
		Vector3 dp = dg.transform.position;
		int key = (Mathf.RoundToInt(dp.x) * 73856093) ^ (Mathf.RoundToInt(dp.y) * 19349663) ^ (Mathf.RoundToInt(dp.z) * 83492791);
		if (!s_crRoutes.TryGetValue(key, out CrRoute rt))
		{
			if (Time.time >= _dgNextEntrance)
			{
				_dgNextEntrance = Time.time + 10f;
				FindEntrance();
			}
			Vector3 door = _dgDoorIn != Vector3.zero ? _dgDoorIn : base.transform.position;
			Room first = CrRoomAt(rooms, door) ?? CrRoomAt(rooms, base.transform.position);
			if (first == null)
			{
				return null;
			}
			rt = new CrRoute { Room = first, In = door, Face = first.transform.position - door };
			s_crRoutes[key] = rt;
			if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: starting in room \"{first.name}\" from the entrance at {MHR_Mover.Fmt(door)} (CR2)");
		}
		// a pile from step 2 broken: on into the room past it
		foreach (CrNext n in rt.Pending)
		{
			if (!CrPileLeftAt(n.Pile, n.At))
			{
				if (rt.Room != null)
				{
					rt.Cleared.Add(rt.Room);
				}
				rt.Room = n.Room;
				rt.In = n.In;
				rt.Face = n.Face;
				rt.Pending.Clear();
				if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: on into the next room \"{n.Room.name}\" by the doorway at {MHR_Mover.Fmt(n.In)} (CR2)");
				break;
			}
		}
		if (rt.Room == null)
		{
			s_crRoutes.Remove(key);
			return null;
		}
		// CR3 (John 11-28 23:17Z: "most of the piles are between rooms and so partly in one and another"): each pile is
		// measured by its nearest point. P1: a doorway pile = its nearest point within CrDoorNear (flat) of one of the
		// room's doorways, in the room's box or not; a room pile = its nearest point in the box and not a doorway pile.
		// P2: room piles, then the room's doorway piles, then the next rooms' piles - each group left-most first, the
		// first one it can walk to (MHR_Mover.Reachable, CrFirstReach) taken; one it can't reach is only skipped this pick.
		List<KeyValuePair<Room, Vector3>> next = CrNextRooms(rt.Room, rooms);
		List<CrCand> bodyPiles = new List<CrCand>();   // CR5 B1: the room's body piles (in it or its doorways)
		List<CrCand> roomPiles = new List<CrCand>();
		List<CrCand> doorPiles = new List<CrCand>();
		List<CrCand> nextPiles = new List<CrCand>();
		foreach (GameObject g in cands)
		{
			if (g == null)
			{
				continue;
			}
			Vector3 gp = g.transform.position;
			CrCand c = new CrCand { Pile = g, Left = CrLeft(rt.In, rt.Face, gp) };
			if (CrDoorOfPile(rt.Room, g, out Vector3 door))
			{
				// a doorway pile: the room past that doorway (none known = it stays in this room)
				foreach (KeyValuePair<Room, Vector3> kv in next)
				{
					if (Vector3.Distance(kv.Value, door) <= CrJoinNear)
					{
						c.Room = kv.Key;
						break;
					}
				}
				c.Room = c.Room ?? rt.Room;
				c.Door = door;
				c.What = "doorway";
				if (_crBodyIds.Contains(g.GetInstanceID()))
				{
					c.What = "body";
					bodyPiles.Add(c);
				}
				else
				{
					doorPiles.Add(c);
				}
			}
			else if (CrInRoom(rt.Room, NearestOfVein(g, rt.Room.transform.position)))
			{
				c.What = _crBodyIds.Contains(g.GetInstanceID()) ? "body" : "room";
				(c.What == "body" ? bodyPiles : roomPiles).Add(c);
			}
			else
			{
				foreach (KeyValuePair<Room, Vector3> kv in next)
				{
					if (CrInRoom(kv.Key, NearestOfVein(g, kv.Key.transform.position)))
					{
						c.Room = kv.Key;
						c.Door = kv.Value;
						c.What = "next room \"" + kv.Key.name + "\"";
						nextPiles.Add(c);
						break;
					}
				}
			}
			if (c.What == null && CompanionsPlugin.LogDetailed)
			{
				Log($"  Crypt pick: pile at {MHR_Mover.Fmt(gp)} - not in this room, its doorways or the rooms next to it (CR3)");
			}
		}
		// CR5 B1 (John 11-28 23:34Z: "Kill the enemies, then the body piles, then work on that rooms muck piles"): the
		// enemies are the fights and the gate before this pick; then the body piles, then the room's muck piles
		CrCand pick = CrFirstReach(bodyPiles);
		if (pick != null)
		{
			CrSay(rt, pick.Pile, $"Crypt: room \"{rt.Room.name}\", the left-most body pile at {MHR_Mover.Fmt(pick.Pile.transform.position)} (CR5)");
			return pick.Pile;
		}
		pick = CrFirstReach(roomPiles);
		if (pick != null)
		{
			CrSay(rt, pick.Pile, $"Crypt: room \"{rt.Room.name}\", the left-most pile at {MHR_Mover.Fmt(pick.Pile.transform.position)} (CR2)");
			return pick.Pile;
		}
		// CR5 B2/B3 (John 23:34Z: "Once a room has been cleared"): no body or muck piles left in the room - it is cleared;
		// the loot in the cleared rooms (chests, pick-up items), nearest first, before the way into the next room
		if (bodyPiles.Count == 0 && roomPiles.Count == 0)
		{
			rt.Cleared.Add(rt.Room);
		}
		if (CrStartLoot(rt, rooms))
		{
			wait = true;
			return null;
		}
		// CR4 (John 11-28 23:23Z: "we should work on one at a time if there is another room beyond. Otherwise it will be
		// hard to tell what rooms have been cleared"): while another companion has a step-2 pile with a room past it
		// (still there), the others take only a doorway pile with no room past it - else they wait (pick nothing: the
		// normal idle; fighting stays as it is, John 23:24Z)
		CrNext held = null;
		foreach (CrNext n in rt.Pending)
		{
			GameObject live = n.Room != rt.Room ? CrLiveAt(n.Pile, n.At) : null;
			if (live != null)
			{
				int id = live.GetInstanceID();
				if (id != _claimedTargetId && s_claimedTargets.Contains(id))
				{
					held = n;
					break;
				}
			}
		}
		if (held != null)
		{
			doorPiles.RemoveAll(c => c.Room != rt.Room);
			pick = CrFirstReach(doorPiles);
			if (pick != null)
			{
				_crWaitSaid = false;
				CrSay(rt, pick.Pile, $"Crypt: room \"{rt.Room.name}\", a doorway pile with no room past it at {MHR_Mover.Fmt(pick.Pile.transform.position)} (CR4)");
				return pick.Pile;
			}
			wait = true;
			if (!_crWaitSaid && CompanionsPlugin.LogNormal)
			{
				LogInfo($"Crypt: waiting - another companion is opening the way into \"{held.Room.name}\" (CR4)");
			}
			_crWaitSaid = true;
			return null;
		}
		_crWaitSaid = false;
		pick = CrFirstReach(doorPiles) ?? CrFirstReach(nextPiles);
		if (pick != null)
		{
			GameObject best = pick.Pile;
			bool known = false;
			foreach (CrNext n in rt.Pending)
			{
				if (n.Pile == best)
				{
					known = true;
					break;
				}
			}
			if (!known)
			{
				rt.Pending.Add(new CrNext { Pile = best, At = best.transform.position, Room = pick.Room, In = pick.Door, Face = pick.Door - rt.Room.transform.position });
			}
			CrSay(rt, best, $"Crypt: room \"{rt.Room.name}\" is clear - the left-most {pick.What} pile on into \"{pick.Room.name}\" at {MHR_Mover.Fmt(best.transform.position)} (CR2)");
			return best;
		}
		// nothing in 1 or 2: the nearest (the scan's pick); the route moves to its room
		GameObject near = null;
		float nd = float.MaxValue;
		foreach (GameObject g in cands)
		{
			if (g == null)
			{
				continue;
			}
			float d = Vector3.Distance(g.transform.position, base.transform.position);
			if (d < nd)
			{
				nd = d;
				near = g;
			}
		}
		if (near != null)
		{
			Room r = CrRoomAt(rooms, near.transform.position);
			if (r != null && r != rt.Room)
			{
				rt.Cleared.Add(rt.Room);
				rt.Room = r;
				rt.In = base.transform.position;
				rt.Face = near.transform.position - base.transform.position;
				rt.Pending.Clear();
				if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: no pile left in this room or the rooms next to it - the nearest, in room \"{r.name}\" (CR2)");
			}
		}
		return near;
	}

	private sealed class CrCand
	{
		public GameObject Pile;
		public float Left;
		public Room Room;
		public Vector3 Door;
		public string What;
	}

	private const float CrReachNear = 2f;   // CR3 (NEW): the route has to end this close to the pile's nearest point (pickaxe reach 1.8 m rounded up)

	// CR3 P1: the current room's doorway nearest the pile, measured from the pile's nearest point to each doorway (flat)
	private bool CrDoorOfPile(Room r, GameObject g, out Vector3 door)
	{
		door = Vector3.zero;
		float bd = CrDoorNear;
		bool any = false;
		foreach (RoomConnection rc in r.GetConnections())
		{
			if (rc == null)
			{
				continue;
			}
			Vector3 dp = rc.transform.position;
			float d = CrFlat(NearestOfVein(g, dp), dp);
			if (d <= bd)
			{
				bd = d;
				door = dp;
				any = true;
			}
		}
		return any;
	}

	// CR3 P2: the left-most pile of the group it can walk to (checked in left order, stops at the first)
	private CrCand CrFirstReach(List<CrCand> group)
	{
		group.Sort((x, y) => y.Left.CompareTo(x.Left));
		foreach (CrCand c in group)
		{
			Vector3 np = NearestOfVein(c.Pile, base.transform.position);
			bool ok = MHR_Mover.Reachable(base.transform.position, np, CrReachNear);
			if (CompanionsPlugin.LogDetailed) Log($"  Crypt pick: {c.What} pile at {MHR_Mover.Fmt(c.Pile.transform.position)} (left {c.Left:F0} deg) - {(ok ? "can walk to it" : "can't walk to it, skipped for now")} (CR3)");
			if (ok)
			{
				return c;
			}
		}
		return null;
	}

	private void CrSay(CrRoute rt, GameObject g, string msg)
	{
		if (rt.Said.Add(g.GetInstanceID()) && CompanionsPlugin.LogNormal)
		{
			LogInfo(msg);
		}
	}
}
