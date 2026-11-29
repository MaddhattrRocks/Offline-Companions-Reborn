using System.Collections.Generic;
using UnityEngine;

namespace Companions;

// CR6 M1 (John 11-28 23:54Z, replaces CR5 A1): a cracked pile (MineRock5) in a dungeon - before swinging, a place to
// stand where the game's own pickaxe swing (OvSwingFirstIs, the copy of Attack.DoMeleeAttack's rays) meets THIS pile
// first, that it can walk to. Parts nearest first; round each part, rings 0.8 / 1.2 / 1.6 m out from its edge, 12
// directions each (John: "Yes"), put down on the walkable floor; the first that passes is taken. It walks there, swings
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

	private bool CrStandTarget => _target != null && _targetType == "MineRock5" && InDungeonAt(_target.transform.position);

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
		_crStandFor = _target;
		_crStandOk = false;
		_crStandPart = null;
		MineRock5 m5 = _target.GetComponent<MineRock5>();
		if (m5 == null || Pathfinding.instance == null)
		{
			return;
		}
		Attack a = FindBestTool(2)?.m_shared?.m_attack;
		Vector3 me = base.transform.position;
		List<Collider> parts = new List<Collider>();
		foreach (Transform t in _target.transform)
		{
			Collider c = t.gameObject.activeSelf ? t.GetComponent<Collider>() : null;
			if (c != null)
			{
				parts.Add(c);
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
					if (!Pathfinding.instance.FindValidPoint(out Vector3 pt, q, r, Pathfinding.AgentType.Humanoid))
					{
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
					if (!OvSwingFirstIs(a, pt, b.center, null, x => x == m5, out _))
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
		if (Vector3.Distance(base.transform.position, _crStand) <= CrStandAt)
		{
			EnterAttacking();
			return true;
		}
		MHR_Mover.Go(_ai, dt, _crStand, CrStandAt * 0.5f, false, "Gather");
		if (MHR_Mover.GaveUp(_ai))
		{
			if (CompanionsPlugin.LogNormal) LogInfo($"Crypt: can't get to the place {MHR_Mover.Fmt(_crStand)} - another one (CR6)");
			_crStandBad.Add(_crStand);
			CrStandSearch();
		}
		return true;
	}
}
