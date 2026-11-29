using System.Collections.Generic;
using UnityEngine;

namespace Companions;

// CR6 M1 (John 11-28 23:54Z, replaces CR5 A1): a pile in a dungeon (cracked or whole, M1b) - before swinging, a place to
// stand where the game's own pickaxe swing (OvSwingFirstIs, the copy of Attack.DoMeleeAttack's rays) meets THIS pile
// first, that it can walk to. Parts nearest first; round each part, rings 0.8 / 1.2 / 1.6 m out from its edge, 12
// directions each (John: "Yes"), put down on the floor (a down-ray, M1a; the game's FindValidPoint is broken); the first that passes is taken. It walks there, swings
// from within 0.7 m (the mod's good-spot distance), facing that part - no stepping in, no re-approach. A part breaks:
// a new search. The CR3 retry: a new search with the failed place left out. No place at all: it leaves the pile.
public partial class HarvestController
{
	private static readonly float[] CrStandRings = { 0.8f, 1.2f, 1.6f };   // CR6 (NEW, John OK): out from the part's edge

	private const int CrStandDirs = 12;          // CR6: as the mod's hop search (MHR_Mover.FindHopBridge)

	private const float CrStandAt = 0.7f;        // CR6: the good-spot distance (HarvestController good spot)

	private GameObject _crStandFor;              // the pile the search was for (null = none done)

	private bool _crStandOk;                     // a place was found

	private Collider _crStandPart;

	private Vector3 _crStand;

	private readonly List<Vector3> _crStandBad = new List<Vector3>();

	private int _crPreMiss;                      // M1c: pre-swing tests failed (M1d: wherever it stands - no walk back)

	private const float CrSurfaceUp = 0.5f;      // P3 (NEW, John OK 11-29 00:49Z): the ray finding the real surface, above its feet

	private const float CrTurned = 4f;           // P2: faces the point within the game's step between the swing's rays

	private Vector3 _crFace;                     // P2: the point the walking check faced when it passed (the swing faces it)

	private bool _crHasFace;

	private Vector3 _crStep;                     // P4: stepping on toward this point of the real surface (fixed on arrival)

	private bool _crStepping;

	// P1 (John 11-29 00:47Z): piles whose every part left is under the floor - finished, for the game session (like the route)
	private static readonly HashSet<int> s_crDone = new HashSet<int>();

	internal static bool CrDone(GameObject pile)
	{
		return pile != null && s_crDone.Contains(pile.GetInstanceID());
	}

	// P3 (John 11-29 00:47Z: the pile's real surface, not its box): where a ray from the swing's height toward the part's
	// middle meets the part itself (Collider.Raycast: that collider only, hollow meshes too); none = the part's middle
	private static Vector3 CrSurface(Collider part, Vector3 from, Attack a)
	{
		Vector3 o = from + Vector3.up * (a != null ? a.m_attackHeight : 1f);
		Vector3 d = part.bounds.center - o;
		float len = d.magnitude;
		if (len > 0.001f && part.Raycast(new Ray(o, d / len), out RaycastHit h, len))
		{
			return h.point;
		}
		return part.bounds.center;
	}

	private readonly RaycastHit[] _crSeenHits = new RaycastHit[16];

	// the pile's live parts (a cracked pile: its active pieces; a whole one: its solid colliders)
	private List<Collider> CrParts(GameObject pile)
	{
		List<Collider> parts = new List<Collider>();
		if (pile == null)
		{
			return parts;
		}
		if (pile.GetComponent<MineRock5>() != null)
		{
			foreach (Transform t in pile.transform)
			{
				Collider c = t.gameObject.activeSelf ? t.GetComponent<Collider>() : null;
				if (c != null)
				{
					parts.Add(c);
				}
			}
		}
		else
		{
			foreach (Collider c in pile.GetComponentsInChildren<Collider>())
			{
				if (c != null && c.enabled && !c.isTrigger)
				{
					parts.Add(c);
				}
			}
		}
		return parts;
	}

	// F2 (John 11-29 01:02Z: "They just need to clear what is in front of them"): a straight line from its swing height
	// to the part's real surface meets this pile before anything else (the swing's own layers; characters skipped)
	private bool CrSeen(Collider part, Vector3 from, Attack a, System.Func<Collider, bool> mine)
	{
		if (s_swMask < 0)
		{
			s_swMask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "piece_nonsolid", "terrain", "character", "character_net", "character_ghost", "hitbox", "character_noenv", "vehicle");
		}
		Vector3 o = from + Vector3.up * (a != null ? a.m_attackHeight : 1f);
		Vector3 d = CrSurface(part, from, a) - o;
		float len = d.magnitude;
		if (len < 0.001f)
		{
			return true;
		}
		int n = Physics.RaycastNonAlloc(o, d / len, _crSeenHits, len + 0.05f, s_swMask, QueryTriggerInteraction.Ignore);
		Collider first = null;
		float fd = float.MaxValue;
		for (int i = 0; i < n; i++)
		{
			RaycastHit h = _crSeenHits[i];
			if (h.collider == null || h.distance >= fd || h.collider.GetComponentInParent<Character>() != null)
			{
				continue;
			}
			first = h.collider;
			fd = h.distance;
		}
		return first == null || mine(first);
	}

	// F2: the live parts, seen ones first, each group nearest real surface first
	private List<Collider> CrPartsInFront(GameObject pile, Vector3 me, Attack a, System.Func<Collider, bool> mine, out int seen)
	{
		List<Collider> parts = CrParts(pile);
		Dictionary<Collider, float> key = new Dictionary<Collider, float>();
		seen = 0;
		foreach (Collider c in parts)
		{
			bool s = CrSeen(c, me, a, mine);
			if (s)
			{
				seen++;
			}
			key[c] = (s ? 0f : 100000f) + Vector3.Distance(me, CrSurface(c, me, a));
		}
		parts.Sort((x, y) => key[x].CompareTo(key[y]));
		return parts;
	}

	private System.Func<Collider, bool> CrMine(GameObject pile)
	{
		bool cracked = _targetType == "MineRock5";
		return c => c != null && (cracked ? (Component)c.GetComponentInParent<MineRock5>() : c.GetComponentInParent<Destructible>()) is Component k && k.gameObject == pile;
	}

	// M1b (John 11-29 00:10Z): every crypt pile - a cracked one (MineRock5) and a whole one / body pile (Destructible)
	private bool CrStandTarget => _target != null && (_targetType == "MineRock5" || _targetType == "Destructible") && InDungeonAt(_target.transform.position);

	private bool CrStandActive => _crStandOk && _crStandFor == _target && _crStandPart != null && _crStandPart.gameObject.activeSelf && CrStandTarget;

	// a place for the current pile (search when it's a new pile or its part broke); true = there is one
	private bool CrStandEnsure()
	{
		if (!CrStandTarget)
		{
			return false;
		}
		if (_crStandFor != _target)
		{
			_crStandBad.Clear();
			CrStandSearch();
		}
		else if (_crStandOk && (_crStandPart == null || !_crStandPart.gameObject.activeSelf))
		{
			CrStandSearch();
		}
		return _crStandOk;
	}

	// the CR3 retry: the place failed - a new search without it
	private void CrStandFailed()
	{
		if (!CrStandTarget || _crStandFor != _target)
		{
			return;
		}
		if (_crStandOk)
		{
			_crStandBad.Add(_crStand);
		}
		CrStandSearch();
	}

	private void CrStandSearch()
	{
		if (_ai != null)
		{
			MHR_Mover.Release(_ai);   // M1e: the walk to the next place starts the mover's stuck clocks over
		}
		_crPreMiss = 0;
		_crStandFor = _target;
		_crStandOk = false;
		_crStandPart = null;
		_crHasFace = false;
		_crStepping = false;
		GameObject pile = _target;
		// the first thing the swing meets must be part of this pile
		System.Func<Collider, bool> mine = CrMine(pile);
		Attack a = FindBestTool(2)?.m_shared?.m_attack;
		Vector3 me = base.transform.position;
		// F2: what is in front first - parts it can see, nearest real surface first (was: nearest box middle)
		List<Collider> parts = CrPartsInFront(pile, me, a, mine, out int seenParts);
		int tried = 0;
		int floors = 0;      // P1: places with a floor found
		int under = 0;       // P1: of them, the part's top under that floor
		int missDirs = 0;    // P5: directions where the surface ray met nothing
		System.Text.StringBuilder sizes = new System.Text.StringBuilder();
		foreach (Collider part in parts)
		{
			Bounds b = part.bounds;
			float top = b.max.y;   // the collider's highest point (the rock's own, not padded)
			float lowFloor = float.MaxValue;
			// P3: the surface ray at CrSurfaceUp above its feet, or just under the part's top when the part is lower
			float h = Mathf.Min(me.y + CrSurfaceUp, top - 0.05f);
			float reach = Mathf.Max(b.extents.x, b.extents.z) + 2f;
			for (int k = 0; k < CrStandDirs; k++)
			{
				Vector3 dir = Quaternion.Euler(0f, k * (360f / CrStandDirs), 0f) * Vector3.forward;
				Vector3 from = new Vector3(b.center.x, h, b.center.z) + dir * reach;
				if (!part.Raycast(new Ray(from, -dir), out RaycastHit sh, reach))
				{
					missDirs++;
					continue;
				}
				foreach (float r in CrStandRings)
				{
					Vector3 q = new Vector3(sh.point.x, me.y, sh.point.z) + dir * r;
					// M1a (John 11-29 00:10Z): put down on the floor with a straight-down ray like the mod's hop search
					// (MHR_Mover.FindHopBridge: from 1.5 m above, its layers); landing on the pile itself = no spot
					if (!Physics.Raycast(new Vector3(q.x, me.y + 1.5f, q.z), Vector3.down, out RaycastHit fh, 12f, MHR_Mover.Mask()) || mine(fh.collider))
					{
						continue;
					}
					Vector3 pt = fh.point;
					floors++;
					lowFloor = Mathf.Min(lowFloor, pt.y);
					// P1 (John 11-29 00:47Z): its top under the floor here - the floor stops every swing first
					if (top < pt.y)
					{
						under++;
						continue;
					}
					bool bad = false;
					foreach (Vector3 v in _crStandBad)
					{
						if (CrFlat(v, pt) < 0.25f)
						{
							bad = true;
							break;
						}
					}
					if (bad)
					{
						continue;
					}
					tried++;
					if (!OvSwingFirstIs(a, pt, b.center, CrSurface(part, pt, a), mine, out _, anyRay: true, gameOrigin: true))   // M1d any ray; P2/P3 the game's start point, facing its real surface
					{
						continue;
					}
					if (!MHR_Mover.Reachable(me, pt, CrStandAt))
					{
						continue;
					}
					_crStandOk = true;
					_crStandPart = part;
					_crStand = pt;
					if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: a place to swing at \"{_target.name}\" from: {MHR_Mover.Fmt(pt)} at part {MHR_Mover.Fmt(b.center)} ({tried} place(s) tried; {seenParts} of {parts.Count} part(s) in sight) (CR6, F2)");
					return;
				}
			}
			sizes.Append($" [{b.size.x:F1} x {b.size.y:F1} x {b.size.z:F1}, top {top:F2}, floor {(lowFloor < float.MaxValue ? lowFloor.ToString("F2") : "none")}]");
		}
		// P1: every place found round it has the part's top under the floor - nothing of it can be hit: finished
		if (floors > 0 && under == floors)
		{
			s_crDone.Add(pile.GetInstanceID());
			if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: every part left of \"{_target.name}\" ({parts.Count}) is under the floor - finished (P1)");
			if (CompanionsPlugin.LogDetailed) Log($"Crypt: its parts (size, top, lowest floor found):{sizes} - {missDirs} direction(s) where the surface ray met nothing (P5)");
			return;
		}
		if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: no place to swing at \"{_target.name}\" from - none of {tried} place(s) round its {parts.Count} part(s) has the swing meet it first and a way there (CR6)");
		if (CompanionsPlugin.LogDetailed) Log($"Crypt: its parts (size, top, lowest floor found):{sizes} - {under} of {floors} place(s) had the part's top under the floor, {missDirs} direction(s) where the surface ray met nothing (P5)");
	}

	// Moving: true = handled here (walking to the place, starting the swings, or leaving the pile)
	private bool CrStandMove(float dt)
	{
		if (!CrStandTarget)
		{
			return false;
		}
		CrStandEnsure();
		if (!_crStandOk)
		{
			if (CrDone(_target))
			{
				// P1: finished - no give-up, nothing said; the scan skips it from now on
				if (CompanionsPlugin.LogNormal) LogInfo($"Leaving \"{_target.name}\" - finished, the rest is under the floor (P1)");
				ResetToIdle();
				return true;
			}
			if (CompanionsPlugin.LogNormal) LogInfo($"Leaving \"{_target.name}\" - no place to swing at it from (CR6)");
			if (RockGiveUp())
			{
				SayGaveUp(GiveUpWhy.OutOfReach, "no place to swing from (CR6)");
			}
			_blacklist[_target.GetInstanceID()] = Time.time;
			ResetToIdle();
			return true;
		}
		// M1e (John 11-29 00:34Z): like a player walking up until the pickaxe connects - within the rock try distance
		// (attack range + 1.2 m, HarvestController's re-approach distance) the swing test from where it is, facing the
		// part's own rock (P3: its real surface); it passes = that point is the one the swing faces (P2), swing
		Vector3 me = base.transform.position;
		Attack a = ReflectionHelper.GetRightItem(_humanoid)?.m_shared?.m_attack ?? FindBestTool(2)?.m_shared?.m_attack;
		Vector3 rock = CrSurface(_crStandPart, me, a);
		if (Vector3.Distance(me, rock) <= GetAttackRange() + 1.2f)
		{
			if (OvSwingFirstIs(a, me, _crStandPart.bounds.center, rock, CrMine(_crStandFor), out _, anyRay: true, gameOrigin: true))
			{
				_crFace = rock;
				_crHasFace = true;
				if (CompanionsPlugin.LogDetailed) Log($"Crypt: the swing connects from {MHR_Mover.Fmt(me)} - swinging from here (M1e)");
				EnterAttacking();
				return true;
			}
		}
		float at = CrStandAt;
		// P4 (John 11-29 00:47Z: "It should keep stepping forward"): at the place and the swing doesn't connect - on
		// toward the real surface (that point fixed now, so the mover's own clocks can end the walk)
		if (!_crStepping && Vector3.Distance(me, _crStand) <= at)
		{
			_crStepping = true;
			// F2: toward what is in front - the nearest part of this pile it can see (none seen = the searched part)
			List<Collider> front = CrPartsInFront(_crStandFor, me, a, CrMine(_crStandFor), out int seenNow);
			Vector3 toward = seenNow > 0 ? CrSurface(front[0], me, a) : rock;
			_crStep = new Vector3(toward.x, me.y, toward.z);
			if (CompanionsPlugin.LogDetailed) Log($"Crypt: at the place {MHR_Mover.Fmt(_crStand)}, the swing doesn't connect yet - stepping on toward the rock {MHR_Mover.Fmt(toward)} ({(seenNow > 0 ? "the nearest part in sight" : "no part in sight - the searched one")}) (P4, F2)");
		}
		if (_crStepping)
		{
			if (CrFlat(me, _crStep) <= at * 0.5f)
			{
				if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: got up to the rock at {MHR_Mover.Fmt(_crStep)} and the swing doesn't connect - another place (P4)");
				_crStandBad.Add(_crStand);
				CrStandSearch();
				return true;
			}
			MHR_Mover.Go(_ai, dt, _crStep, at * 0.5f, false, "Gather");
		}
		else
		{
			MHR_Mover.Go(_ai, dt, _crStand, at * 0.5f, false, "Gather");
		}
		// F1 (replaces M1e's no-headway check, which the mover's own unstuck step always reset first): every walk ends
		// on the mover's own stuck rule - it gave up, or it started an unstuck step (MHR_Mover.Stuck, as the silver vein)
		if (MHR_Mover.Stuck(_ai))
		{
			if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: can't get {(_crStepping ? "on to the rock from" : "to")} the place {MHR_Mover.Fmt(_crStand)} - another one (F1)");
			if (CompanionsPlugin.LogDetailed) Log($"Crypt: the last swing check from {MHR_Mover.Fmt(me)} met first: {_crLastBlock ?? "nothing"} (F4)");
			_crStandBad.Add(_crStand);
			CrStandSearch();
		}
		return true;
	}

	// M1c: is the first thing the swing meets, from where it stands facing the way it faces, this pile?
	// P2: the same check as the walking one - the game's start point, the body's look tilt; only once the body faces
	// the stored point within CrTurned (not yet = one of the 2 tries, with the same 0.25 s wait)
	private bool CrPreSwingOk(ItemDrop.ItemData tool)
	{
		// F3: a new search (a part broke mid-swing) cleared the facing point - straight back to the walking check
		if (!_crHasFace)
		{
			if (CompanionsPlugin.LogDetailed) Log("Crypt: a new place after a part broke - back to walking up until the swing connects (F3)");
			_crPreMiss = 0;
			_reapproach = true;
			_attackFaceLocked = false;
			_moveTimer = 0f;
			_moveLogTimer = 0f;
			_moveTargetLocked = false;
			_state = HarvestState.Moving;
			return false;
		}
		Attack a = tool?.m_shared?.m_attack ?? FindBestTool(2)?.m_shared?.m_attack;
		Vector3 me = base.transform.position;
		Vector3 fwd = base.transform.forward;
		fwd.y = 0f;
		float off = 0f;
		if (_crHasFace)
		{
			Vector3 fl = _crFace - me;
			fl.y = 0f;
			if (fl.sqrMagnitude >= 0.1f)
			{
				off = Vector3.Angle(fwd, fl);
			}
		}
		bool turned = off <= CrTurned;
		Vector3? look = _character != null ? _character.GetLookDir() : (Vector3?)null;
		if (turned && OvSwingFirstIs(a, me, _crStandPart.bounds.center, me + base.transform.forward, CrMine(_crStandFor), out _, anyRay: true, gameOrigin: true, look: look))
		{
			_crPreMiss = 0;
			return true;
		}
		_crPreMiss++;
		_attackTimer = 0.25f;   // the existing retry wait (dodge / stagger), turning toward the part meanwhile
		if (CompanionsPlugin.LogDetailed) Log($"Crypt: check before the swing {(turned ? "failed" : "waits - not turned yet")} at {MHR_Mover.Fmt(me)}: body {off:F0} deg off the facing point, hand point {_crLastHand.x:F2}/{_crLastHand.y:F2}/{_crLastHand.z:F2} (side/up/forward), tilt {_crLastTilt:F0} deg; met first: {_crLastBlock ?? "nothing"} (P5, F4)");
		if (_crPreMiss >= 2)
		{
			if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: from {MHR_Mover.Fmt(me)} no ray of the swing would meet the pile (2 tries) - another place (M1d)");
			CrStandFailed();
			_reapproach = true;
			_attackFaceLocked = false;
			_moveTimer = 0f;
			_moveLogTimer = 0f;
			_moveTargetLocked = false;
			_state = HarvestState.Moving;
		}
		return false;
	}
}
