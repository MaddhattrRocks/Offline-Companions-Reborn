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
		GameObject pile = _target;
		bool cracked = _targetType == "MineRock5";
		// the first thing the swing meets must be part of this pile
		System.Func<Collider, bool> mine = c => c != null && (cracked ? (Component)c.GetComponentInParent<MineRock5>() : c.GetComponentInParent<Destructible>()) is Component k && k.gameObject == pile;
		Attack a = FindBestTool(2)?.m_shared?.m_attack;
		Vector3 me = base.transform.position;
		List<Collider> parts = new List<Collider>();
		if (cracked)
		{
			foreach (Transform t in _target.transform)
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
			foreach (Collider c in _target.GetComponentsInChildren<Collider>())
			{
				if (c != null && c.enabled && !c.isTrigger)
				{
					parts.Add(c);
				}
			}
		}
		parts.Sort((x, y) => Vector3.Distance(me, x.bounds.center).CompareTo(Vector3.Distance(me, y.bounds.center)));
		int tried = 0;
		foreach (Collider part in parts)
		{
			Bounds b = part.bounds;
			float edge = Mathf.Max(b.extents.x, b.extents.z);
			foreach (float r in CrStandRings)
			{
				for (int k = 0; k < CrStandDirs; k++)
				{
					Vector3 dir = Quaternion.Euler(0f, k * (360f / CrStandDirs), 0f) * Vector3.forward;
					Vector3 q = new Vector3(b.center.x, me.y, b.center.z) + dir * (edge + r);
					// M1a (John 11-29 00:10Z): put down on the floor with a straight-down ray like the mod's hop search
					// (MHR_Mover.FindHopBridge: from 1.5 m above, its layers); landing on the pile itself = no spot
					if (!Physics.Raycast(new Vector3(q.x, me.y + 1.5f, q.z), Vector3.down, out RaycastHit fh, 12f, MHR_Mover.Mask()) || mine(fh.collider))
					{
						continue;
					}
					Vector3 pt = fh.point;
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
					if (!OvSwingFirstIs(a, pt, b.center, SafeClosestPoint(part, pt), mine, out _, anyRay: true))   // M1d: any ray, facing its own rock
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
					if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: a place to swing at \"{_target.name}\" from: {MHR_Mover.Fmt(pt)} at part {MHR_Mover.Fmt(b.center)} ({tried} place(s) tried) (CR6)");
					return;
				}
			}
		}
		if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: no place to swing at \"{_target.name}\" from - none of {tried} place(s) round its {parts.Count} part(s) has the swing meet it first and a way there (CR6)");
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
		// part's own rock; it passes = stop here and swing
		Vector3 me = base.transform.position;
		Vector3 rock = SafeClosestPoint(_crStandPart, me);
		if (Vector3.Distance(me, rock) <= GetAttackRange() + 1.2f)
		{
			GameObject pile = _crStandFor;
			bool cracked = _targetType == "MineRock5";
			System.Func<Collider, bool> mine = c => c != null && (cracked ? (Component)c.GetComponentInParent<MineRock5>() : c.GetComponentInParent<Destructible>()) is Component k && k.gameObject == pile;
			Attack a = ReflectionHelper.GetRightItem(_humanoid)?.m_shared?.m_attack ?? FindBestTool(2)?.m_shared?.m_attack;
			if (OvSwingFirstIs(a, me, _crStandPart.bounds.center, rock, mine, out _, anyRay: true))
			{
				if (CompanionsPlugin.LogDetailed) Log($"Crypt: the swing connects from {MHR_Mover.Fmt(me)} - swinging from here (M1e)");
				EnterAttacking();
				return true;
			}
		}
		float at = CrStandAt;
		if (Vector3.Distance(me, _crStand) <= at)
		{
			EnterAttacking();
			return true;
		}
		MHR_Mover.Go(_ai, dt, _crStand, at * 0.5f, false, "Gather");
		// M1e: every walk ends - the mover gave up, or no headway for the mover's own stuck time (8 s)
		if (MHR_Mover.GaveUp(_ai) || MHR_Mover.NoHeadway(_ai) >= MHR_Mover.NoProgressTime)
		{
			if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: can't get to the place {MHR_Mover.Fmt(_crStand)} - another one (M1e)");
			_crStandBad.Add(_crStand);
			CrStandSearch();
		}
		return true;
	}

	// M1c: is the first thing the swing meets, from where it stands facing the way it faces, this pile?
	private bool CrPreSwingOk(ItemDrop.ItemData tool)
	{
		Attack a = tool?.m_shared?.m_attack ?? FindBestTool(2)?.m_shared?.m_attack;
		Vector3 me = base.transform.position;
		GameObject pile = _crStandFor;
		bool cracked = _targetType == "MineRock5";
		System.Func<Collider, bool> mine = c => c != null && (cracked ? (Component)c.GetComponentInParent<MineRock5>() : c.GetComponentInParent<Destructible>()) is Component k && k.gameObject == pile;
		if (OvSwingFirstIs(a, me, _crStandPart.bounds.center, me + base.transform.forward, mine, out _, anyRay: true))
		{
			_crPreMiss = 0;
			return true;
		}
		_crPreMiss++;
		_attackTimer = 0.25f;   // the existing retry wait (dodge / stagger), turning toward the part meanwhile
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
