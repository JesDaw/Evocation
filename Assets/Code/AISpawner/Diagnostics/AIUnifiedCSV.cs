using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using AIEnemy;

/// <summary>
/// New-model diagnostics; the old M6 inspector is retained but its four-term legacy
/// columns must NOT be interpreted as descriptions of this replacement utility model.
/// </summary>
public static class AIUnifiedCSV
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string F(float v) { return v.ToString("R", Inv); }
    static string Q(string value)
    { return "\"" + (value ?? "").Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\""; }
    static string Csv(params string[] values) { return string.Join(",", values); }
    /// <summary>Default location when an explicit export folder is not supplied.</summary>
    public static string DefaultDirectory
    {
        get { return Path.Combine(Application.persistentDataPath, "AIUnifiedDiagnostics"); }
    }

    /// <summary>
    /// Writes the candidate/event reports plus per-attacker threat breakdown to the chosen directory, or to DefaultDirectory.
    /// Directory handling stays independent of UnityEditor so player builds still compile.
    /// </summary>
    public static void Export(IList<AIDecisionRecord> decisions, IList<ExecutionEvent> events,
        string outputDirectory = null)
    {
        TryExport(decisions, events, outputDirectory);
    }

    /// <summary>
    /// Returns false instead of silently writing header-only reports if both histories are empty.
    /// An empty events report is valid if the AI made decisions without completing a purchase.
    /// </summary>
    public static bool TryExport(IList<AIDecisionRecord> decisions, IList<ExecutionEvent> events,
        string outputDirectory = null)
    {
        if (decisions == null || events == null)
        {
            Debug.LogWarning("[Unified AI] CSV export skipped: a history list was null.");
            return false;
        }
        if (decisions.Count == 0 && events.Count == 0)
        {
            Debug.LogWarning("[Unified AI] CSV export skipped: no decisions or execution events in this instance. " +
                "If you already exited Play Mode, the runtime histories were destroyed. " +
                "Use Tools > AI > Export Unified AI CSV (Choose Folder) to copy the last auto-saved run.");
            return false;
        }
        try
        {
            string folder = string.IsNullOrEmpty(outputDirectory) ? DefaultDirectory : outputDirectory;
            Directory.CreateDirectory(folder);
            string stamp = UniqueStamp(folder);
            StringBuilder d = new StringBuilder();
            d.AppendLine("tick,time,phase,decisionSerial,seed,threat,reactivity,activity,allowanceRate,money,allowance,chosenId,commitmentId,action,candidateId,kind,source,name,eligible,funding,rawReactive,rawProactive,normReactive,normProactive,combat,relativeCombat,economic,utility,noise,continuation,noisyUtility,rank,selected,cost,fundingDelay,anchor,target,contactTime,synergy,goalUnitKey,goalCost,estimatedStallSeconds,extraGoalFundingSeconds,baseLossDeadlineSeconds,reason");
            foreach (AIDecisionRecord r in decisions)
            {
                foreach (InvestmentCandidate c in r.candidates)
                {
                    d.AppendLine(Csv(r.tickId.ToString(Inv), F(r.gameTime), r.phaseIndex.ToString(Inv),
                        r.decisionSerial.ToString(Inv), r.seed.ToString(Inv), F(r.op.threat),
                        F(r.op.reactivity), F(r.op.activity), F(r.op.desiredSpendRate),
                        r.moneyBefore.ToString(Inv), F(r.allowanceBefore), r.selectedCandidateId.ToString(Inv),
                        r.commitmentId.ToString(Inv), Q(r.action), c.candidateId.ToString(Inv),
                        c.kind.ToString(), c.source.ToString(), Q(c.label), c.eligible ? "1" : "0",
                        c.funding.ToString(), F(c.rawReactive), F(c.rawProactive),
                        F(c.normReactive), F(c.normProactive), F(c.combat), F(c.relativeCombat), F(c.economic),
                        F(c.utility), F(c.noiseFactor), F(c.continuationBonusApplied),
                        F(c.noisyUtility), c.rank.ToString(Inv), c.selected ? "1" : "0",
                        F(c.totalCost), F(c.fundingDelaySeconds), c.anchorInstanceId.ToString(Inv),
                        c.targetId.ToString(Inv), F(c.plannedContactTime), F(c.synergyConfidence),
                        c.fundingGoalUnitKey.ToString(Inv), F(c.fundingGoalCost),
                        F(c.stallSecondsEstimated), F(c.stallAddedFundingSeconds),
                        F(c.defensiveDeadlineSeconds),
                        Q(c.rejectReason + "; " + c.fundingNote + "; " + c.synergyNote)));
                }
            }
            string decisionsPath = Path.Combine(folder, stamp + "_candidates.csv");
            File.WriteAllText(decisionsPath, d.ToString());
            StringBuilder x = new StringBuilder();
            x.AppendLine("time,commitmentId,kind,unit,unitKey,result,moneyBefore,moneyAfter,allowanceBefore,allowanceAfter,deviationFromDue,detail");
            foreach (ExecutionEvent e in events)
                x.AppendLine(Csv(F(e.time), e.commitmentId.ToString(Inv), Q(e.kind), Q(e.unitName),
                    e.unitKey.ToString(Inv), (e.kind == "Spawned" || (e.kind == "SpawnFailed" && e.unitKey != 0)
                        ? e.result.ToString() : ""), e.moneyBefore.ToString(Inv),
                    e.moneyAfter.ToString(Inv), F(e.allowanceBefore), F(e.allowanceAfter),
                    F(e.deviationFromIdealDue), Q(e.detail)));
            string eventsPath = Path.Combine(folder, stamp + "_events.csv");
            File.WriteAllText(eventsPath, x.ToString());
            // One record per live enemy unit per OODA tick, plus an empty row on quiet ticks.
            // This separates measurement failures (missing base Stats / zone fallbacks)
            // from model assumptions (containment, time urgency, normalized saturation).
            StringBuilder threatCsv = new StringBuilder();
            threatCsv.AppendLine("tick,time,normalizedThreat,rawPressure,baseHp,baseMaxHp,baseHpFraction,hpSensitivity,basePositionKnown,baseHealthKnown,referenceStrength,attackersCount,unitId,unitName,zoneId,hp,dps,speed,reach,distanceToBase,arrivalSeconds,strength,zoneOutcome,containment,residual,urgency,contribution,zoneFallback,note");
            foreach (AIDecisionRecord r in decisions)
            {
                ThreatDiagnostic t = r.threatDetail;
                if (t == null) continue;
                int count = Math.Max(1, t.units.Count);
                for (int i = 0; i < count; i++)
                {
                    ThreatUnitDiagnostic u = i < t.units.Count ? t.units[i] : null;
                    threatCsv.AppendLine(Csv(r.tickId.ToString(Inv), F(r.gameTime), F(t.normalizedThreat),
                        F(t.rawPressure), F(t.baseHp), F(t.baseMaxHp), F(t.baseHpFraction),
                        F(t.baseSensitivity), t.basePositionKnown ? "1" : "0", t.baseHealthKnown ? "1" : "0",
                        F(t.referenceStrength), t.attackersCount.ToString(Inv),
                        u != null ? u.unitId.ToString(Inv) : "", Q(u != null ? u.unitName : ""),
                        u != null ? u.zoneId.ToString(Inv) : "", u != null ? F(u.hp) : "",
                        u != null ? F(u.dps) : "", u != null ? F(u.speed) : "", u != null ? F(u.reach) : "",
                        u != null ? F(u.distanceToBase) : "", u != null ? F(u.arrivalSeconds) : "",
                        u != null ? F(u.strength) : "", u != null ? F(u.zoneOutcome) : "",
                        u != null ? F(u.containment) : "", u != null ? F(u.residual) : "",
                        u != null ? F(u.urgency) : "", u != null ? F(u.contribution) : "",
                        u != null ? (u.zoneFallback ? "1" : "0") : "", Q(t.note)));
                }
            }
            string threatPath = Path.Combine(folder, stamp + "_threat.csv");
            File.WriteAllText(threatPath, threatCsv.ToString());
            Debug.Log("[Unified AI] CSV export succeeded (" + decisions.Count + " decision ticks, " +
                events.Count + " execution events). Folder: " + Path.GetFullPath(folder)
                + "\nCandidates: " + decisionsPath + "\nEvents: " + eventsPath
                + "\nThreat: " + threatPath);
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError("[Unified AI] CSV export failed: " + ex);
            return false;
        }
    }

    static string UniqueStamp(string folder)
    {
        string time = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", Inv);
        string stem = time;
        int counter = 1;
        while (File.Exists(Path.Combine(folder, stem + "_candidates.csv")) ||
               File.Exists(Path.Combine(folder, stem + "_events.csv")))
            stem = time + "_" + counter++;
        return stem;
    }

    static bool HasDataRow(string path)
    {
        using (StreamReader r = new StreamReader(path))
        {
            r.ReadLine(); // column header
            string line;
            while ((line = r.ReadLine()) != null)
                if (!string.IsNullOrWhiteSpace(line)) return true;
        }
        return false;
    }

    /// <summary>
    /// After leaving Play Mode there is no runtime harness history. The latest nonempty
    /// candidates/events PAIR in persistentDataPath is the authoritative last saved run.
    /// Header-only historical exports are deliberately skipped.
    /// </summary>
    public static bool TryGetLatestSavedRun(out string candidatesPath, out string eventsPath)
    {
        candidatesPath = null;
        eventsPath = null;
        try
        {
            if (!Directory.Exists(DefaultDirectory)) return false;
            string[] files = Directory.GetFiles(DefaultDirectory, "*_candidates.csv");
            Array.Sort(files, StringComparer.Ordinal);
            for (int i = files.Length - 1; i >= 0; i--)
            {
                string candidate = files[i];
                const string suffix = "_candidates.csv";
                if (!candidate.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                string correspondingEvents = candidate.Substring(0, candidate.Length - suffix.Length) + "_events.csv";
                if (!File.Exists(correspondingEvents) || !HasDataRow(candidate)) continue;
                candidatesPath = candidate;
                eventsPath = correspondingEvents;
                return true;
            }
        }
        catch (Exception ex) { Debug.LogError("[Unified AI] Could not find last saved run: " + ex); }
        return false;
    }

    /// <summary>Copy the last automatically saved run into a user-selected directory.</summary>
    public static bool TryCopyLatestSavedRun(string outputDirectory)
    {
        string candidate, events;
        if (!TryGetLatestSavedRun(out candidate, out events))
        {
            Debug.LogWarning("[Unified AI] No saved nonempty run found in " + DefaultDirectory +
                ". Start Play Mode, let the AI make decisions, then stop Play Mode to auto-save.");
            return false;
        }
        try
        {
            string folder = string.IsNullOrEmpty(outputDirectory) ? DefaultDirectory : outputDirectory;
            Directory.CreateDirectory(folder);
            string stamp = UniqueStamp(folder);
            string candidateCopy = Path.Combine(folder, stamp + "_candidates.csv");
            string eventsCopy = Path.Combine(folder, stamp + "_events.csv");
            File.Copy(candidate, candidateCopy);
            File.Copy(events, eventsCopy);
            string threatSource = candidate.Substring(0, candidate.Length - "_candidates.csv".Length) + "_threat.csv";
            string threatCopy = Path.Combine(folder, stamp + "_threat.csv");
            if (File.Exists(threatSource)) File.Copy(threatSource, threatCopy);
            Debug.Log("[Unified AI] Last saved Play Mode run copied from " + DefaultDirectory +
                "\nCandidates: " + candidateCopy + "\nEvents: " + eventsCopy
                + (File.Exists(threatCopy) ? "\nThreat: " + threatCopy : ""));
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogError("[Unified AI] Could not copy last saved run: " + ex);
            return false;
        }
    }

    public static bool LogLatestSavedRun()
    {
        string candidate, events;
        if (!TryGetLatestSavedRun(out candidate, out events))
        {
            Debug.LogWarning("[Unified AI] No saved nonempty unified run in " + DefaultDirectory);
            return false;
        }
        string threat = candidate.Substring(0, candidate.Length - "_candidates.csv".Length) + "_threat.csv";
        Debug.Log("[Unified AI] Last auto-saved run:\nCandidates: " + candidate + "\nEvents: " + events
            + (File.Exists(threat) ? "\nThreat: " + threat : ""));
        return true;
    }
}
