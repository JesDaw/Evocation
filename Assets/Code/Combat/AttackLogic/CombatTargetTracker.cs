using System.Collections.Generic;
using UnityEngine;

public sealed class CombatTargetTracker
{
    readonly Dictionary<CombatAction, Dictionary<int, long>> _entryOrderByAction =
        new Dictionary<CombatAction, Dictionary<int, long>>();
    long _nextEntryOrder;

    public void Observe(CombatAction action, IList<Stats> candidates)
    {
        if (action == null) return;
        Dictionary<int, long> entryOrder = GetEntryOrder(action);
        var current = new HashSet<int>();
        var newTargets = new List<Stats>();

        if (candidates != null)
        {
            foreach (Stats candidate in candidates)
            {
                if (candidate == null || candidate._IsDead) continue;
                int id = candidate.GetInstanceID();
                if (!current.Add(id)) continue;
                if (!entryOrder.ContainsKey(id)) newTargets.Add(candidate);
            }
        }

        newTargets.Sort((a, b) => a.GetInstanceID().CompareTo(b.GetInstanceID()));
        foreach (Stats target in newTargets)
            entryOrder[target.GetInstanceID()] = _nextEntryOrder++;

        var staleIds = new List<int>();
        foreach (int id in entryOrder.Keys)
            if (!current.Contains(id)) staleIds.Add(id);
        foreach (int id in staleIds)
            entryOrder.Remove(id);
    }

    public List<Stats> OrderCandidates(
        CombatAction action,
        Vector2 origin,
        IList<Stats> candidates,
        Stats preferredTarget = null)
    {
        Observe(action, candidates);
        Dictionary<int, long> entryOrder = action != null ? GetEntryOrder(action) : null;
        var ordered = new List<Stats>();
        if (candidates != null)
            foreach (Stats target in candidates)
                if (target != null && !target._IsDead && !ordered.Contains(target))
                    ordered.Add(target);

        ordered.Sort((a, b) =>
        {
            float distanceA = Vector2.Distance(origin, a.transform.position);
            float distanceB = Vector2.Distance(origin, b.transform.position);
            int distanceCompare = distanceA.CompareTo(distanceB);
            if (distanceCompare != 0) return distanceCompare;

            bool samePosition = (a.transform.position - b.transform.position).sqrMagnitude <= 0.000001f;
            if (samePosition && entryOrder != null)
            {
                long orderA = entryOrder.TryGetValue(a.GetInstanceID(), out long aOrder) ? aOrder : long.MaxValue;
                long orderB = entryOrder.TryGetValue(b.GetInstanceID(), out long bOrder) ? bOrder : long.MaxValue;
                int entryCompare = orderA.CompareTo(orderB);
                if (entryCompare != 0) return entryCompare;
            }

            return a.GetInstanceID().CompareTo(b.GetInstanceID());
        });

        if (preferredTarget != null && !preferredTarget._IsDead)
        {
            int preferredIndex = ordered.IndexOf(preferredTarget);
            if (preferredIndex > 0)
            {
                ordered.RemoveAt(preferredIndex);
                ordered.Insert(0, preferredTarget);
            }
        }

        return ordered;
    }

    Dictionary<int, long> GetEntryOrder(CombatAction action)
    {
        if (!_entryOrderByAction.TryGetValue(action, out Dictionary<int, long> entryOrder))
        {
            entryOrder = new Dictionary<int, long>();
            _entryOrderByAction.Add(action, entryOrder);
        }
        return entryOrder;
    }
}
