using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HuntHelper;
using HuntHelper.Managers;
using HuntHelper.Utilities;
using Newtonsoft.Json;

internal static class STriggerOverlayChecks
{
    public static readonly (string Name, Action Run)[] Tests =
    [
        ("S trigger overlay defaults off, persists settings, and covers all 47 zones across 2.0-7.0", CatalogAndConfigDefaults),
        ("S trigger structured log matching covers kills, gathers, exact bird eggs, >=50 fishmeal, HQ steak and arbitrary discards", EventAndItemMatching),
        ("Wee Ea census measures 10m horizontal radius, ignores NaN, counts visible total and deduplicates owners", WeeEaCensusChecks),
        ("S trigger store isolates world/territory/instance, persists, expires after 45m and resets on kill", StoreIsolationAndPersistence),
        ("S trigger FATE tracker handles Sansheya 1862 chain, Senmurv 831 mutex, Orghana 1259 and Nunyunuwi no-fail timer", FateTrackerChecks),
    ];

    private static void Check(bool cond, string msg)
    {
        if (!cond) throw new InvalidOperationException(msg);
    }

    private static void CatalogAndConfigDefaults()
    {
        var cfg = new Configuration();
        Check(!cfg.ShowSTriggerOverlay, "trigger overlay must default off");
        Check(cfg.STriggerOverlayAutoCount, "auto count defaults on when user enables overlay");
        cfg.ShowSTriggerOverlay = true;
        cfg.STriggerOverlayActionMapsOnly = true;
        var reloaded = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(cfg))!;
        Check(reloaded.ShowSTriggerOverlay && reloaded.STriggerOverlayActionMapsOnly, "trigger overlay settings round-trip");

        Check(STriggerCatalog.AllZones.Count == 47, $"expected 47 S-rank zones (2.0-7.0), got {STriggerCatalog.AllZones.Count}");
        Check(STriggerCatalog.ByTerritory.Count == 47, "all territory IDs must be unique");
        Check(STriggerCatalog.AllZones.Count(z => z.Expansion == "2.0") == 17, "expected 17 ARR zones");
        Check(STriggerCatalog.AllZones.Count(z => z.Expansion == "3.0") == 6, "expected 6 HW zones");
        Check(STriggerCatalog.AllZones.Count(z => z.Expansion == "4.0") == 6, "expected 6 SB zones");
        Check(STriggerCatalog.AllZones.Count(z => z.Expansion == "5.0") == 6, "expected 6 ShB zones");
        Check(STriggerCatalog.AllZones.Count(z => z.Expansion == "6.0") == 6, "expected 6 EW zones");
        Check(STriggerCatalog.AllZones.Count(z => z.Expansion == "7.0") == 6, "expected 6 DT zones");

        var win = STriggerCatalog.EvaluateWindow(613, 0);
        Check(win != null && win.Text.Length > 0, "Ruby Sea returns moon window status");
        Check(STriggerCatalog.EvaluateWindow(147, 0) == null, "Minhocao has no clock/moon window");
    }

    private static void EventAndItemMatching()
    {
        // Kills
        Check(STriggerCatalog.MatchEvent(147, STriggerEventKind.Kill, 113, 1)?.Key == "earth", "Earth Sprite kill");
        Check(STriggerCatalog.MatchEvent(402, STriggerEventKind.Kill, 3540, 1)?.Key == "chimera", "Chimera kill");
        Check(STriggerCatalog.MatchEvent(147, STriggerEventKind.Kill, 3540, 1) == null, "Wrong territory kill ignored");
        Check(STriggerCatalog.MatchEvent(613, STriggerEventKind.Kill, 5751, 1)?.Key == "clionid", "Naked Yumemi kill");
        Check(STriggerCatalog.MatchEvent(612, STriggerEventKind.Kill, 5671, 1)?.Key == "leshy", "Leshy kill");
        Check(STriggerCatalog.MatchEvent(817, STriggerEventKind.Kill, 8789, 1)?.Key == "vessel", "Ronkan vessel kill");
        Check(STriggerCatalog.MatchEvent(957, STriggerEventKind.Kill, 10701, 1)?.Key == "flowering", "Asvattha kill");
        Check(STriggerCatalog.MatchEvent(959, STriggerEventKind.Kill, 10463, 1)?.Key == "thinker", "Thinker kill");

        // Discards
        Check(STriggerCatalog.MatchItemLog(621, 720, 12345, 99)?.Key == "trash", "Salt and Light arbitrary discard");
        Check(STriggerCatalog.MatchItemLog(621, 9930, 12345, 99) == null, "Non-720 log ignored");
        Check(STriggerCatalog.MatchItemLog(813, 720, 27850, 1)?.Key == "rail", "Tyger rail discard");
        Check(STriggerCatalog.MatchItemLog(961, 720, 36256, 4) == null &&
              STriggerCatalog.MatchItemLog(961, 720, 36256, 6) == null &&
              STriggerCatalog.MatchItemLog(961, 720, 36256, 5)?.Key == "bird-eggs", "Ophioneus exact 5 eggs");
        Check(STriggerCatalog.MatchItemLog(1189, 720, 7767, 49) == null &&
              STriggerCatalog.MatchItemLog(1189, 720, 7767, 50)?.Key == "fishmeal" &&
              STriggerCatalog.MatchItemLog(1189, 720, 7767, 99)?.Key == "fishmeal", "Neyoozoteel >= 50 fishmeal");

        // Gathers
        Check(STriggerCatalog.MatchItemLog(134, 1050, 7760, 1)?.Key == "la-soil", "Grade 3 La Noscean Topsoil");
        Check(STriggerCatalog.MatchItemLog(138, 1049, 7593, 1)?.Key == "leek", "La Noscean Leek");
        Check(STriggerCatalog.MatchItemLog(400, 1050, 12634, 2)?.Key == "flower", "Seventh Heaven");
        Check(STriggerCatalog.MatchItemLog(814, 1049, 1_027_759, 1)?.Key == "cotton", "HQ Dwarven Cotton");

        // Craft HQ
        Check(STriggerCatalog.MatchItemLog(1191, 1157, 44091, 1) == null &&
              STriggerCatalog.MatchItemLog(1191, 1157, 1_044_091, 3)?.Key == "steak", "Atticus requires HQ Moqueca/Steak");
    }

    private static void WeeEaCensusChecks()
    {
        var c = new WeeEaCensus(new(100, 0, 200));
        c.Observe(new(106, 900, 208), 423, null, 11); // dist 10.0 horizontal (y ignored)
        c.Observe(new(100, 50, 190), 423, null, 11);  // same owner
        c.Observe(new(106.1f, 0, 208), 423, null, 12); // outside 10m but visible
        c.Observe(new(float.NaN, 0, 200), 423, null, 13); // invalid pos
        c.Observe(new(100, 0, 200), 0, "小异亚", 0xE0000000); // fallback CN name, sentinel owner
        c.Observe(new(100, 0, 200), 424, "其他", 14); // other minion
        Check(c.NearbyCount == 3 && c.UniqueNearbyOwners == 1 && c.TotalVisibleCount == 4 && c.OtherVisibleCount == 1,
            $"unexpected Wee Ea census: nearby={c.NearbyCount}, unique={c.UniqueNearbyOwners}, total={c.TotalVisibleCount}, other={c.OtherVisibleCount}");
    }

    private static void StoreIsolationAndPersistence()
    {
        var dir = Directory.CreateTempSubdirectory("HHT-STrigger-");
        var now = new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
        try
        {
            var s1 = new STriggerScope("红玉海", 402, 1);
            var s2 = new STriggerScope("红玉海", 402, 2);
            var s3 = new STriggerScope("水晶塔", 402, 1);

            var store = new STriggerCounterStore(dir.FullName, clock: () => now);
            Check(store.Adjust(s1, "chimera", 12), "adjust s1");
            Check(!store.Adjust(s1, "cotton", 1), "wrong zone key rejected");
            Check(store.Adjust(s2, "chimera", 4), "adjust s2");
            Check(store.Adjust(s3, "hydra", 7), "adjust s3");
            Check(store.Get(s1, "chimera") == 12 && store.Get(s2, "chimera") == 4 && store.Get(s3, "hydra") == 7, "scope isolation");

            now = now.AddSeconds(6);
            store.Tick();
            var reloaded = new STriggerCounterStore(dir.FullName, clock: () => now);
            Check(reloaded.Get(s1, "chimera") == 12 && reloaded.Get(s3, "hydra") == 7, "persisted across reload");

            Check(reloaded.ResetTerritoryWorld("红玉海", 402), "reset on kill");
            Check(reloaded.Get(s1, "chimera") == 0 && reloaded.Get(s2, "chimera") == 0 && reloaded.Get(s3, "hydra") == 7, "kill reset only killed world");

            now = now.AddMinutes(46);
            Check(reloaded.Get(s3, "hydra") == 0, "45-min expiry clears stale counts");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    private static void FateTrackerChecks()
    {
        var dir = Directory.CreateTempSubdirectory("HHT-STriggerFate-");
        var now = new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
        try
        {
            var store = new STriggerCounterStore(dir.FullName, clock: () => now);
            var tracker = new STriggerFateTracker();

            // 7.0 Sansheya (1190, Fate 1862, 95-lvl placeholders excluding 1867)
            var shaScope = new STriggerScope("水晶塔", 1190, 1);
            var shaZone = STriggerCatalog.ByTerritory[1190];
            var active = tracker.UpdateFateWatch(shaScope, shaZone,
                [
                    new(1862, "恶魔的火种——饮火魔", 95, 40, 100, ObservedFateKind.Running),
                    new(1860, "针针棘棘乔迁路", 95, 0, 101, ObservedFateKind.Preparing),
                    new(1867, "蛇王得酷热涅：苏醒的征兆", 95, 10, 102, ObservedFateKind.Running),
                ], store);
            Check(active.TargetActive && active.PlaceholderLevelCount == 2,
                $"expected Sansheya active with 2/2 95-lvl placeholders excluding 1867, got active={active.TargetActive}, count={active.PlaceholderLevelCount}");

            _ = tracker.UpdateFateWatch(shaScope, shaZone,
                [new(1862, "恶魔的火种——饮火魔", 95, 100, 100, ObservedFateKind.Ended)], store);
            Check(store.Get(shaScope, "flame-fate") == 1, "Sansheya completion adds +1");
            // Duplicate ended poll does not double count
            _ = tracker.UpdateFateWatch(shaScope, shaZone,
                [new(1862, "恶魔的火种——饮火魔", 95, 100, 100, ObservedFateKind.Ended)], store);
            Check(store.Get(shaScope, "flame-fate") == 1, "duplicate ended ignored");
            // Failed chain resets to 0
            _ = tracker.UpdateFateWatch(shaScope, shaZone,
                [new(1862, "恶魔的火种——饮火魔", 95, 10, 200, ObservedFateKind.Failed)], store);
            Check(store.Get(shaScope, "flame-fate") == 0, "Sansheya failure resets chain");

            // 3.0 Senmurv (398, Fate 831, mutex 830/832/838)
            var senScope = new STriggerScope("水晶塔", 398, 0);
            var senZone = STriggerCatalog.ByTerritory[398];
            var senSum = tracker.UpdateFateWatch(senScope, senZone,
                [new(830, "分界河", 53, 20, 300, ObservedFateKind.Running)], store);
            Check(senSum.ActiveMutexNames.SequenceEqual(["分界河"]), "Senmurv mutex reported");

            // 4.0 Orghana (622, Fate 1259)
            var orgScope = new STriggerScope("水晶塔", 622, 0);
            var orgZone = STriggerCatalog.ByTerritory[622];
            _ = tracker.UpdateFateWatch(orgScope, orgZone,
                [new(1259, "石人英雄——格尔该朝鲁", 65, 50, 400, ObservedFateKind.Running)], store);
            var orgDone = tracker.UpdateFateWatch(orgScope, orgZone,
                [new(1259, "石人英雄——格尔该朝鲁", 65, 100, 400, ObservedFateKind.Ended)], store);
            Check(orgDone.LastSuccess == true, "Orghana tracks completion");

            // 2.0 Nunyunuwi (146) no-fail 1-hour timer
            var nunScope = new STriggerScope("水晶塔", 146, 0);
            var n1 = tracker.UpdateNoFailHour(nunScope, [new(999, "测试危命", 45, 0, 500, ObservedFateKind.Preparing)], now);
            Check(n1.Remaining == TimeSpan.FromHours(1), "no-fail starts at 60m");
            now = now.AddMinutes(10);
            // Preparing FATE vanished without Ended -> treated as failed timeout & resets timer!
            var n2 = tracker.UpdateNoFailHour(nunScope, [], now);
            Check(n2.Remaining == TimeSpan.FromHours(1) && n2.LastFailedText.Contains("超时未开"), "vanished preparing FATE resets no-fail timer");
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
