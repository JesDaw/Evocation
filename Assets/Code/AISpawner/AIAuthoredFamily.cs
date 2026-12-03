// AIAuthoredFamily.cs -- Stage 3 helpers.  Pure C#, no UnityEngine.
//
// Authored compositions (USER-CONFIRMED 2026-12-03):
//   * ONE designer-set score for the whole authored FAMILY, plus an array of ordered exact-unit sequences.
//   * The family competes as ONE candidate on the shared final-utility scale.
//   * If the family wins, a VALID preset is drawn at random with reproducible (keyed) RNG.
//   * No per-preset score, no per-template reactive rescore.  Duplicate unit entries are allowed.
//   * Templates with a unit missing from the CURRENT phase roster are excluded (by asset identity,
//     never by display name).  Unaffordable-now is NOT invalid: it stays a fundable future investment.
//
// D8 default (proposed, flagged for approval):  the family score is FIXED.  It is not adjusted by
// threat and it is not discounted by funding delay.  Funding feasibility is evaluated only to
// exclude templates that can NEVER be funded (cost above the top wallet tier).
using System;
using System.Collections.Generic;

namespace AIEnemy
{
    public sealed class AuthoredTemplateDef
    {
        public int templateId;
        public string name = "";
        public bool enabled = true;
        public int[] unitKeys = new int[0];       // ScriptableStats asset identities, order and duplicates preserved
        public string[] unitNames = new string[0];
    }

    public sealed class AuthoredValidation
    {
        public readonly List<AuthoredTemplateDef> valid = new List<AuthoredTemplateDef>();
        public readonly List<string> exclusions = new List<string>();
    }

    [Serializable]
    public sealed class AuthoredFamilyParams
    {
        public int maxTemplateLength = 12;     // longer sequences are REJECTED visibly, never silently truncated
    }

    public static class AIAuthoredFamily
    {
        /// <summary>
        /// Validates the family for the current phase.  `inRoster` and `unitCost` must come from the current
        /// phase roster (asset identity).  `topWalletCapacity` is the highest tier capacity (never-fundable test).
        /// </summary>
        public static AuthoredValidation Validate(IList<AuthoredTemplateDef> templates, Func<int, bool> inRoster,
            Func<int, float> unitCost, int topWalletCapacity, AuthoredFamilyParams prm)
        {
            AuthoredValidation v = new AuthoredValidation();
            if (templates == null) return v;
            for (int i = 0; i < templates.Count; i++)
            {
                AuthoredTemplateDef t = templates[i];
                string label = t == null ? "template #" + i : "template '" + t.name + "' (id " + t.templateId + ")";
                if (t == null) { v.exclusions.Add(label + ": null entry"); continue; }
                if (!t.enabled) { v.exclusions.Add(label + ": disabled"); continue; }
                if (t.unitKeys == null || t.unitKeys.Length == 0) { v.exclusions.Add(label + ": empty sequence"); continue; }
                if (prm != null && t.unitKeys.Length > prm.maxTemplateLength)
                { v.exclusions.Add(label + ": " + t.unitKeys.Length + " units exceeds the supported length " + prm.maxTemplateLength + " (rejected, not truncated)"); continue; }

                bool ok = true;
                for (int k = 0; k < t.unitKeys.Length && ok; k++)
                {
                    int key = t.unitKeys[k];
                    string nm = t.unitNames != null && k < t.unitNames.Length ? t.unitNames[k] : "#" + k;
                    if (key == 0) { v.exclusions.Add(label + ": null unit reference at position " + k); ok = false; }
                    else if (!inRoster(key)) { v.exclusions.Add(label + ": '" + nm + "' is not in the current phase roster"); ok = false; }
                    else
                    {
                        float c = unitCost(key);
                        if (!AIMath.IsFinite(c) || c < 0f) { v.exclusions.Add(label + ": invalid cost for '" + nm + "'"); ok = false; }
                        else if (c > topWalletCapacity) { v.exclusions.Add(label + ": '" + nm + "' costs " + c + " which no wallet tier can hold"); ok = false; }
                    }
                }
                if (ok) v.valid.Add(t);
            }
            return v;
        }

        /// <summary>Reproducible uniform draw among VALID templates (keyed by seed + decision serial).</summary>
        public static AuthoredTemplateDef Draw(ulong seed, int decisionSerial, IList<AuthoredTemplateDef> valid)
        {
            if (valid == null || valid.Count == 0) return null;
            int idx = AIRng.Index(seed, decisionSerial, 0x41555448 /* "AUTH" */, valid.Count);
            return idx < 0 ? null : valid[idx];
        }

        /// <summary>Total cost of the whole sequence (informational; funding proceeds item by item).</summary>
        public static float TotalCost(AuthoredTemplateDef t, Func<int, float> unitCost)
        {
            float sum = 0f;
            for (int i = 0; i < t.unitKeys.Length; i++) sum += unitCost(t.unitKeys[i]);
            return sum;
        }

        /// <summary>
        /// Builds the single family candidate.  Its utility is the fixed designer score (clamped to [0,1])
        /// on the shared final scale.  Returns null when no valid template exists (no spurious candidate).
        /// </summary>
        public static InvestmentCandidate BuildFamilyCandidate(float familyScore, AuthoredValidation v, int candidateId, int rngKey,
            Func<int, float> unitCost)
        {
            if (v == null || v.valid.Count == 0) return null;
            InvestmentCandidate c = new InvestmentCandidate
            {
                candidateId = candidateId, rngKey = rngKey, kind = CandidateKind.AuthoredFamily, source = CandidateSource.Authored,
                label = "Authored family (" + v.valid.Count + " valid preset" + (v.valid.Count == 1 ? "" : "s") + ")"
            };
            // informational funding forecast: cheapest first purchase across valid presets
            float cheapestFirst = float.PositiveInfinity;
            for (int i = 0; i < v.valid.Count; i++)
                cheapestFirst = Math.Min(cheapestFirst, unitCost(v.valid[i].unitKeys[0]));
            c.totalCost = 0f; // Unknown before a valid preset is drawn: not a fake package price.
            c.combat = AIMath.Clamp01(familyScore);
            c.economic = 1f;
            c.utility = c.combat;                 // FIXED score (D8 default): no threat adjustment, no delay discount
            c.funding = FundingStatus.AffordableNow;  // refined by the harness with the real wallet/allowance
            c.fundingNote = "fixed family score; preset drawn only if this candidate wins; minimum first cost="
                + (float.IsInfinity(cheapestFirst) ? "none" : cheapestFirst.ToString("F1"));
            return c;
        }
    }

    // ===================================================================== upgrade reservation policy (D9)

    [Serializable]
    public sealed class UpgradeReservationParams
    {
        public float emergencyThreat = 0.85f;      // PROVISIONAL: threat at which a pending upgrade saving is released
        public float reentryLockoutSeconds = 10f;  // PROVISIONAL: prevents rapid flip-flop after an emergency release
    }

    /// <summary>
    /// Explicit, logged emergency release of a pending upgrade reservation plus a re-entry lockout.
    /// Never forces a cheap unit purchase: it only frees the reservation and lets the normal comparison run.
    /// </summary>
    public sealed class UpgradeReservationPolicy
    {
        public UpgradeReservationParams prm = new UpgradeReservationParams();
        float lockedUntil = -1f;
        public float LockedUntil { get { return lockedUntil; } }

        public bool ShouldEmergencyRelease(float threat, float now)
        {
            return threat >= prm.emergencyThreat && now >= 0f;
        }

        public void RegisterRelease(float now) { lockedUntil = now + prm.reentryLockoutSeconds; }

        /// <summary>True while a new Upgrade commitment may not be entered (after an emergency release).</summary>
        public bool IsLockedOut(float now) { return now < lockedUntil; }
    }
}
