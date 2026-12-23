using System;
using System.Collections.Generic;
using System.Text;
using CellMenu;
using GameData;
using RandomLevel.Core;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// Every expedition the game can currently be played, read from the rundown blocks the game has loaded.
    ///
    /// There is deliberately **no dependency on an active expedition**: in the main menu (NoLobby) or before the
    /// player has picked anything, <c>RundownManager.ActiveExpedition</c> / <c>GetActiveExpeditionData()</c> may be
    /// empty, and the menu must still be able to offer a random level. The blocks come from
    /// <c>RundownManager.m_parsedRundownDatas</c> (every rundown the session parsed) plus the rundown page's
    /// <c>m_currentRundownData</c> (the block it is drawing), and the rows are the game's own
    /// <c>ExpeditionInTierData</c> objects - never cloned from a missing "active" one.
    ///
    /// Unlock state: the game's <c>CreateUnlockDatas</c> rows are merged by the row's real <c>expIndex</c>; a row
    /// the game did not return is asked about individually (<c>CheckExpeditionUnlocked</c>), and if that cannot be
    /// answered either the expedition counts as locked (it is never force-selectable).
    ///
    /// Index check: the native <c>RundownDataBlock.GetExpeditionData(tier, index)</c> lookup is calibrated per block
    /// against the block's own rows (bias 0 / +1 / -1, whichever matches most), so a row whose index the native
    /// lookup does not resolve to the same layout is dropped. If no bias matches at all the mapping is unknown and
    /// the whole block is skipped: an unverifiable index is never silently accepted.
    /// </summary>
    internal static class LevelSource
    {
        /// <summary>
        /// The key &lt;-&gt; block pairing the last enumeration got from the game itself (page selection key, page icon key,
        /// registered block). Filled at the end of <see cref="LoadedBlocks"/> every time the catalog is read, so the apply
        /// path never has to trust <c>RundownManager.TryGetRundownDataBlock</c> alone.
        /// </summary>
        private static readonly Dictionary<string, RundownDataBlock> _keyedBlocks =
            new Dictionary<string, RundownDataBlock>(StringComparer.Ordinal);

        private static readonly eRundownTier[] Tiers =
        {
            eRundownTier.TierA, eRundownTier.TierB, eRundownTier.TierC, eRundownTier.TierD, eRundownTier.TierE,
        };

        /// <summary>One sector (rundown) as the plugin read it: its native key and the levels that survived the filters.</summary>
        public sealed class SectorPool
        {
            public string Key;
            public string Source;
            public int Rows;
            public List<PlayableLevel> Levels = new List<PlayableLevel>();
            public string Detail = string.Empty;
        }

        public static List<PlayableLevel> Enumerate(LevelCatalog.Options options, out string detail)
        {
            return EnumerateSectors(options, out _, out detail);
        }

        /// <summary>
        /// Every playable level, plus the same levels grouped by the sector they belong to. The grouping is what the
        /// scope decision needs: one sector (the current/last trusted/cold-start one) or all sectors, and the log can
        /// then say how many levels each sector contributed.
        /// </summary>
        public static List<PlayableLevel> EnumerateSectors(LevelCatalog.Options options, out List<SectorPool> sectors,
            out string detail)
        {
            sectors = new List<SectorPool>();
            var merged = new List<PlayableLevel>();
            LevelRefs.Clear();
            List<RundownDataBlock> blocks = LoadedBlocks(out string blockNote,
                out Dictionary<IntPtr, string> trustedKeys);
            if (blocks.Count == 0)
            {
                detail = "no loaded rundown block (" + blockNote + ")";
                return merged;
            }

            var keys = new StringBuilder();
            var perSector = new StringBuilder();
            var tally = new Tally();
            foreach (RundownDataBlock block in blocks)
            {
                // A key the game itself resolved for this exact block wins: re-deriving it can fail or disagree, and
                // that is how a ring-resolved block used to be dropped as "no native rundown key".
                string key;
                string keySource;
                if (trustedKeys.TryGetValue(block.Pointer, out string trustedKey) && !string.IsNullOrEmpty(trustedKey))
                {
                    key = trustedKey;
                    keySource = "page ring key (trusted pairing)";
                }
                else
                {
                    key = ResolveBlockKey(block, out keySource);
                }
                if (string.IsNullOrEmpty(key))
                {
                    // No native key for this block: its rows cannot be written back safely, so they are not offered.
                    tally.SkippedNoKey++;
                    Plugin.WarnOnce("rundown-key-" + BlockLabel(block), new InvalidOperationException(
                        "rundown block " + BlockLabel(block) + " has no native rundown key"
                        + " (no page icon, not the active rundown, no local rundown key); its expeditions are skipped"));
                    continue;
                }

                int? bias = CalibrateBias(block, key);
                if (!bias.HasValue)
                {
                    // An unverifiable (tier, index) mapping is not silently accepted.
                    tally.SkippedNoIndex++;
                    continue;
                }

                if (keys.Length > 0) keys.Append(',');
                keys.Append(key).Append('(').Append(keySource).Append(')');
                tally.Blocks++;

                var raw = new List<RawLevel>();
                Collect(block, block.TierA, eRundownTier.TierA, key, raw, tally, bias.Value);
                Collect(block, block.TierB, eRundownTier.TierB, key, raw, tally, bias.Value);
                Collect(block, block.TierC, eRundownTier.TierC, key, raw, tally, bias.Value);
                Collect(block, block.TierD, eRundownTier.TierD, key, raw, tally, bias.Value);
                Collect(block, block.TierE, eRundownTier.TierE, key, raw, tally, bias.Value);

                var report = new CatalogReport();
                List<PlayableLevel> levels = LevelCatalog.Build(raw, options, report);
                sectors.Add(new SectorPool
                {
                    Key = key, Source = keySource, Rows = raw.Count, Levels = levels, Detail = report.Summary(),
                });
                merged.AddRange(levels);
                if (perSector.Length > 0) perSector.Append(' ');
                perSector.Append(key).Append('=').Append(levels.Count).Append('/').Append(raw.Count);
            }

            LevelCatalog.Sort(merged);
            detail = "rundowns=" + blocks.Count + " [" + keys + "] active=" + ActiveKeyForLog() + " " + tally
                     + " sectors[" + perSector + "] playable=" + merged.Count;
            return merged;
        }

        /// <summary>The scope candidates for this frame, in the order the game listed the sectors.</summary>
        public static List<SectorCandidate> Candidates(List<SectorPool> sectors)
        {
            var candidates = new List<SectorCandidate>();
            if (sectors == null) return candidates;
            for (int i = 0; i < sectors.Count; i++)
            {
                SectorPool pool = sectors[i];
                if (pool == null) continue;
                candidates.Add(new SectorCandidate(pool.Key, pool.Levels.Count, pool.Rows, pool.Source));
            }
            return candidates;
        }

        /// <summary>The sector one specific level lives in, or null.</summary>
        public static string SectorOf(List<SectorPool> sectors, string levelId)
        {
            if (sectors == null || string.IsNullOrEmpty(levelId)) return null;
            for (int i = 0; i < sectors.Count; i++)
            {
                SectorPool pool = sectors[i];
                if (pool == null) continue;
                for (int j = 0; j < pool.Levels.Count; j++)
                {
                    PlayableLevel level = pool.Levels[j];
                    if (level != null && string.Equals(level.Id, levelId, StringComparison.Ordinal)) return pool.Key;
                }
            }
            return null;
        }

        /// <summary>
        /// The sector the game is really showing or running, read from native evidence only (never from our own config),
        /// with two rules that keep it from lying:
        /// <list type="bullet">
        /// <item>in a lobby the <b>room</b> is authoritative: the session's active rundown wins over any key a page or
        /// window still carries from behind the lobby page;</item>
        /// <item>a page block or an expedition window only counts while it is <b>really drawn</b> - a closed map keeps its
        /// last block, and that leftover is not the chooser's selection.</item>
        /// </list>
        /// Null means "no sector is selected yet".
        /// </summary>
        public static string CurrentSector(out string evidence)
        {
            evidence = "none";

            bool inLobby;
            try { inLobby = SNetwork.SNet.IsInLobby; }
            catch (Exception) { inLobby = false; }

            if (inLobby)
            {
                string active = ActiveRundownKey(out string lobbyWhy);
                if (!string.IsNullOrEmpty(active))
                {
                    if (!KnowsSector(active))
                    {
                        evidence = "active rundown '" + active + "' (" + lobbyWhy + ") is not in the catalog: not committed";
                        return null;
                    }
                    evidence = "active rundown (lobby authoritative)";
                    return active;
                }
            }

            // Only the map stage is a committed view of one sector: the chooser stage has placed nothing (so it cannot
            // name a sector), and a key the catalog does not hold is not a sector at all. The 1.0.4 machine log is the
            // reason for both clauses - 'Local_0' was published as the active rundown while the page had placed nothing,
            // it became the remembered sector, and every press was then refused with "the selected sector has no
            // playable level" although the four real sectors held 33 playable levels between them.
            string stage = PageStage();
            if (!string.Equals(stage, "map", StringComparison.Ordinal))
            {
                evidence = "page stage '" + stage + "': no committed sector";
                return null;
            }

            string pageKey = PageBlockKey(out string pageEvidence);
            if (!string.IsNullOrEmpty(pageKey))
            {
                if (!KnowsSector(pageKey))
                {
                    evidence = "page block '" + pageKey + "' (" + pageEvidence + ") is not in the catalog: not committed";
                    return null;
                }
                evidence = "page block (" + pageEvidence + ")";
                return pageKey;
            }

            // No lobby: the active-expedition packet still carries the key of the room that was just left, so it is NOT
            // read here - the map page's own drawn block (above) and otherwise the locally loaded block are the only
            // statements a room-less map makes. Reading the packet key here pinned the chooser to the previous room's
            // sector (and made a stale key look like the page's selection).
            string loadedKey = LoadedRundownKey(out string loadedWhy);
            if (!string.IsNullOrEmpty(loadedKey) && KnowsSector(loadedKey))
            {
                evidence = "locally loaded rundown (" + loadedWhy + ")";
                return loadedKey;
            }

            evidence = "no committed sector (page stage 'map', no known block drawn)";
            return null;
        }

        /// <summary>
        /// True when the last enumeration bound this key to one of the game's rundown blocks (its own selection/icon key
        /// round trip). An unknown key is never treated as a sector: no draw, no memory, no refusal about its pool.
        /// </summary>
        internal static bool KnowsSector(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            return _keyedBlocks.ContainsKey(key);
        }

        /// <summary>
        /// The block the last enumeration bound to <paramref name="key"/>, for the applier's cross-rundown route. The
        /// native <c>TryGetRundownDataBlock(key)</c> is not enough on its own: on the real PE Pure profile it fails for a
        /// key that the page's own icon had already round-tripped (its PlayFab path answers nothing), which made every
        /// in-room change look like "not a local rundown block".
        /// </summary>
        internal static bool TryGetKeyedBlock(string key, out RundownDataBlock block)
        {
            block = null;
            if (string.IsNullOrEmpty(key)) return false;
            return _keyedBlocks.TryGetValue(key, out block) && block != null;
        }

        /// <summary>
        /// The rundown key carried by the <b>active-expedition packet</b> itself (<c>RundownManager.GetActiveExpeditionData()</c>
        /// → <c>pActiveExpedition.rundownKey</c>, a <c>pString25</c> with a <c>data</c> string). This is the key
        /// <c>MasterSelectActiveExpedition</c> writes into the session command and <c>TrySetActiveExpedition</c> resolves
        /// on the receiving side, so it is the authoritative answer to "which rundown does the room run" - unlike
        /// <c>RundownManager.ActiveRundownKey</c>, which is <c>"Local_" + Globals.Global.RundownIdToLoad</c> (the block
        /// loaded locally, and a cross-block selection never reloads it).
        ///
        /// Interop evidence (Modules-ASM.dll / SNet_ASM.dll metadata): <c>pActiveExpedition.get_rundownKey -> pString25</c>,
        /// <c>SNetwork.SNetStructs+pString25.get_data -> String</c>.
        /// </summary>
        internal static string ActivePacketKey(out string why)
        {
            why = "none";
            try
            {
                pActiveExpedition data = RundownManager.GetActiveExpeditionData();
                var key = data.rundownKey;
                string text = key == null ? null : key.data;
                if (!string.IsNullOrEmpty(text))
                {
                    why = "packet key '" + text + "'";
                    return text;
                }
                why = "the active-expedition packet carries no rundown key";
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("active-packet-key", error);
                why = "packet key unreadable: " + error.GetType().Name;
            }
            return null;
        }

        /// <summary>The session's active rundown key, or null; never throws, and says why in <paramref name="why"/>.</summary>
        private static string ActiveRundownKey(out string why)
        {
            // The packet's own key first: it is what the native selection writes and what the receiver resolves. The
            // locally loaded block is only a fallback for a packet that does not carry one - and only inside a lobby,
            // because outside one the packet still names the room that was left.
            string packet = ActivePacketKey(out string packetWhy);
            if (!string.IsNullOrEmpty(packet))
            {
                why = "authoritative active-expedition packet (" + packetWhy + ")";
                return packet;
            }
            string loaded = LoadedRundownKey(out string loadedWhy);
            why = loaded == null ? "none" : loadedWhy + " (the packet key is not usable: " + packetWhy + ")";
            return loaded;
        }

        /// <summary>
        /// The locally <b>loaded</b> rundown block (<c>RundownManager.ActiveRundownKey</c> = <c>"Local_" + Globals.Global.
        /// RundownIdToLoad</c>). This is what the page can draw without a room; it is never the room's own sector after a
        /// cross-block selection, which is why the lobby path prefers the packet key and the room-less map never reads
        /// the packet at all.
        /// </summary>
        internal static string LoadedRundownKey(out string why)
        {
            why = "not published";
            try
            {
                string active = RundownManager.ActiveRundownKey;
                if (!string.IsNullOrEmpty(active))
                {
                    why = "the locally loaded rundown block ('" + active + "')";
                    return active;
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("sector-current-active", error);
                why = "RundownManager.ActiveRundownKey unreadable: " + error.GetType().Name;
            }
            return null;
        }

        /// <summary>The page's own reveal stage ("selection" / "map" / "revealing"), or "no-page". Diagnostics only.</summary>
        public static string PageStage()
        {
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                CM_PageRundown_New page = layer == null ? null : layer.PageRundownNew;
                return LevelApplier.StageOf(page);
            }
            catch (Exception)
            {
                return "no-page";
            }
        }

        /// <summary>
        /// The sector whose rundown block the page has <b>really placed</b> (<c>m_currentRundownData</c>, resolved), or
        /// null. This is the strict signal a cold start waits for: a ring marked used only means the press was accepted,
        /// while a placed block means the catalog can actually be read for that sector.
        /// </summary>
        public static string PageBlockKey(out string evidence)
        {
            evidence = "no block";
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                CM_PageRundown_New page = layer == null ? null : layer.PageRundownNew;
                if (page == null || page.WasCollected) return null;
                // A closed page keeps its last block. That key is a leftover, not a live statement, so it is not read.
                if (page.gameObject == null || !page.gameObject.activeInHierarchy)
                {
                    evidence = "page not drawn (stale block ignored)";
                    return null;
                }
                RundownDataBlock block = page.m_currentRundownData;
                if (block == null || block.WasCollected) return null;
                string key = ResolveBlockKey(block, out string source);
                if (string.IsNullOrEmpty(key)) return null;
                evidence = "placed block (" + source + ")";
                return key;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("sector-page-block-key", error);
                evidence = "block unreadable";
                return null;
            }
        }

        /// <summary>
        /// The sector the <b>page</b> shows right now, from page evidence only: the block it is drawing, else the ring
        /// it marked as used (<c>CM_RundownSelection.SetIsUsed</c>). The session's authoritative rundown is
        /// deliberately <b>not</b> consulted here: in a hosted lobby it only changes after a change lands, so a
        /// pending press that waited on it would wait forever.
        ///
        /// Null means "the page reports no sector" - the chooser stage, a reveal animation, or two rings marked used
        /// (ambiguous, reported in <paramref name="evidence"/>). It is never replaced by a guess.
        /// </summary>
        public static string PageSector(out string evidence)
        {
            evidence = "no page";
            CM_PageRundown_New page = null;
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                page = layer == null ? null : layer.PageRundownNew;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("sector-page", error);
                evidence = "page unreadable";
                return null;
            }
            if (page == null)
            {
                evidence = "no page";
                return null;
            }

            string stage;
            try
            {
                stage = page.WasCollected ? "collected"
                    : page.m_rundownIsRevealed ? "map"
                    : page.m_selectionIsRevealed ? "selection"
                    : "revealing";
            }
            catch (Exception)
            {
                stage = "unknown";
            }
            if (page.WasCollected)
            {
                evidence = "page collected";
                return null;
            }

            // (a) the block the page is drawing right now.
            try
            {
                RundownDataBlock block = page.m_currentRundownData;
                if (block != null && !block.WasCollected)
                {
                    string key = ResolveBlockKey(block, out string source);
                    if (!string.IsNullOrEmpty(key))
                    {
                        evidence = "page block (" + source + ", stage=" + stage + ")";
                        return key;
                    }
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("sector-page-block", error);
            }

            // (b) the ring the page itself marked as used - its own statement of the sector it shows, available
            // before the block is placed (the reveal animation) and after a ring press.
            try
            {
                var selections = page.m_rundownSelections;
                if (selections != null)
                {
                    int count = selections.Count;
                    string used = null;
                    int usedCount = 0;
                    for (int i = 0; i < count; i++)
                    {
                        CM_RundownSelection selection = selections[i];
                        if (selection == null || selection.WasCollected) continue;
                        if (!selection.m_isUsed) continue;
                        usedCount++;
                        used = selection.RundownKey;
                    }
                    if (usedCount == 1 && !string.IsNullOrEmpty(used))
                    {
                        evidence = "used ring (" + used + ", stage=" + stage + ")";
                        return used;
                    }
                    if (usedCount > 1)
                    {
                        evidence = "used rings are ambiguous (" + usedCount + ", stage=" + stage + ")";
                        return null;
                    }
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("sector-page-ring", error);
            }

            evidence = "no sector on the page (stage=" + stage + ")";
            return null;
        }

        /// <summary>
        /// The sector rings the page is <b>drawing right now</b>, in the page's own order, with their keys. This is the
        /// only thing a cold start can act on when no rundown block has been parsed yet (the real 1.0.3 log shows
        /// exactly that: <c>parsed=0 page=-</c>): the rings exist, carry the game's own rundown keys and can be pressed.
        /// Nothing is invented - a ring whose key is empty is skipped and counted in <paramref name="detail"/>.
        /// </summary>
        public static List<string> Rings(out string detail)
        {
            var keys = new List<string>();
            detail = "no page";
            CM_PageRundown_New page = null;
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                page = layer == null ? null : layer.PageRundownNew;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("sector-rings-page", error);
                detail = "page unreadable";
                return keys;
            }
            if (page == null || page.WasCollected)
            {
                detail = "no page";
                return keys;
            }

            string stage = LevelApplier.StageOf(page);
            try
            {
                var selections = page.m_rundownSelections;
                if (selections == null)
                {
                    detail = "the page lists no rings (stage=" + stage + ")";
                    return keys;
                }
                int count = selections.Count;
                int listed = 0, drawn = 0, noKey = 0;
                for (int i = 0; i < count; i++)
                {
                    CM_RundownSelection selection = selections[i];
                    if (selection == null || selection.WasCollected) continue;
                    listed++;
                    bool onScreen;
                    try { onScreen = selection.gameObject != null && selection.gameObject.activeInHierarchy; }
                    catch (Exception) { onScreen = false; }
                    if (!onScreen) continue;
                    drawn++;
                    string key = selection.RundownKey;
                    if (string.IsNullOrEmpty(key)) { noKey++; continue; }
                    if (!keys.Contains(key)) keys.Add(key);
                }
                detail = "rings listed=" + listed + " drawn=" + drawn + " keyless=" + noKey
                         + " usable=[" + string.Join(",", keys.ToArray()) + "] stage=" + stage;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("sector-rings", error);
                detail = "rings unreadable: " + error.GetType().Name;
            }
            return keys;
        }

        /// <summary>
        /// The rundown blocks the game has loaded: the parsed set, plus the block the rundown page is currently
        /// drawing (which exists even if the parsed dictionary is not populated yet). No active expedition needed.
        /// </summary>
        private static List<RundownDataBlock> LoadedBlocks(out string note,
            out Dictionary<IntPtr, string> trustedKeys)
        {
            var blocks = new List<RundownDataBlock>();
            var seen = new HashSet<IntPtr>();
            trustedKeys = new Dictionary<IntPtr, string>();
            note = "parsed=0 page=-";

            try
            {
                RundownManager manager = RundownManager.Current;
                if (manager != null && !manager.WasCollected)
                {
                    var parsed = manager.m_parsedRundownDatas;
                    if (parsed != null)
                    {
                        int count = 0;
                        foreach (var pair in parsed)
                        {
                            count++;
                            RundownDataBlock block = pair.Value;
                            if (block == null) continue;
                            if (!seen.Add(block.Pointer)) continue;
                            blocks.Add(block);
                        }
                        note = "parsed=" + count + " page=-";
                    }
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-parsed", error);
                note = "parsed=error page=-";
            }

            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                CM_PageRundown_New page = layer == null ? null : layer.PageRundownNew;
                RundownDataBlock current = page == null ? null : page.m_currentRundownData;
                if (current != null && seen.Add(current.Pointer))
                {
                    blocks.Add(current);
                    note += " page=+1";
                }
                else if (current != null)
                {
                    note += " page=dup";
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-page", error);
            }
            // (c) The page's own rundown-selection buttons and expedition icons carry the game's rundown key; the game
            // itself resolves that key to the block. This is what makes a legal pool exist before the parsed
            // dictionary is filled (main menu / first open of the page) - no key is invented, nothing is written.
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                CM_PageRundown_New page = layer == null ? null : layer.PageRundownNew;
                if (page != null)
                {
                    int added = 0;
                    var selections = page.m_rundownSelections;
                    if (selections != null)
                    {
                        int count = selections.Count;
                        for (int i = 0; i < count; i++)
                        {
                            CM_RundownSelection selection = selections[i];
                            if (selection == null) continue;
                            added += AddByKey(blocks, seen, selection.RundownKey, trustedKeys);
                        }
                    }
                    var icons = page.m_expIconsAll;
                    if (icons != null)
                    {
                        int count = icons.Count;
                        for (int i = 0; i < count; i++)
                        {
                            CM_ExpeditionIcon_New icon = icons[i];
                            if (icon == null) continue;
                            added += AddByKey(blocks, seen, icon.RundownKey, trustedKeys);
                        }
                    }
                    if (added > 0) note += " keyed=+" + added;
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-keyed", error);
            }

            // (d) The game's own data-block table: every registered rundown, visited or not, without touching the page.
            // This is the only non-invasive source that can cover a sector nobody has opened yet (Pool/Scope = All).
            int registered = AddRegisteredBlocks(blocks, seen, trustedKeys, out string registeredDetail);
            note += " " + registeredDetail;

            // The key <-> block pairing the game itself answered, kept for this frame's apply path (the applier may only
            // change another local rundown through the block this enumeration bound to the key).
            _keyedBlocks.Clear();
            for (int i = 0; i < blocks.Count; i++)
            {
                RundownDataBlock block = blocks[i];
                if (block == null) continue;
                if (!trustedKeys.TryGetValue(block.Pointer, out string key) || string.IsNullOrEmpty(key)) continue;
                _keyedBlocks[key] = block;
            }

            return blocks;
        }

        /// <summary>
        /// The rundown keys the page has registered as selectable rings, whether or not they are drawn right now (the
        /// register lives behind the lobby page too). No key is invented: it is the game's own list.
        /// </summary>
        public static List<string> SelectionKeys(out string detail)
        {
            var keys = new List<string>();
            detail = "no page";
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                CM_PageRundown_New page = layer == null ? null : layer.PageRundownNew;
                if (page == null || page.WasCollected) return keys;
                var selections = page.m_rundownSelections;
                if (selections == null)
                {
                    detail = "the page registers no rings";
                    return keys;
                }
                int listed = 0, noKey = 0;
                for (int i = 0; i < selections.Count; i++)
                {
                    CM_RundownSelection selection = selections[i];
                    if (selection == null || selection.WasCollected) continue;
                    listed++;
                    string key = selection.RundownKey;
                    if (string.IsNullOrEmpty(key)) { noKey++; continue; }
                    if (!keys.Contains(key)) keys.Add(key);
                }
                detail = "registered rings=" + listed + " keys=" + keys.Count + " keyless=" + noKey
                         + " [" + string.Join(",", keys.ToArray()) + "]";
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("sector-selection-keys", error);
                detail = "rings unreadable: " + error.GetType().Name;
            }
            return keys;
        }

        /// <summary>
        /// Every rundown block the game itself has registered, read from the data-block table
        /// (<c>GameDataBlockBase&lt;RundownDataBlock&gt;.GetAllBlocks()</c>): no page, no lobby navigation, no parsing.
        /// This is what lets <c>Pool/Scope = All</c> really cover sectors nobody has visited yet - the table is the
        /// game's own registry, and every block is addressed by its persistentID (its progression is read per rundown).
        ///
        /// The table alone is <b>not</b> "selectable": it holds every rundown asset the build ships. So a block is taken
        /// only when (1) its key is in the page's own register (<see cref="SelectionKeys"/>, drawn or not), and (2) the
        /// game itself maps that key back to this very block (TryGetRundownDataBlock, or the local key/persistentID
        /// round trip). Anything else is counted and skipped.
        /// </summary>
        private static int AddRegisteredBlocks(List<RundownDataBlock> blocks, HashSet<IntPtr> seen,
            Dictionary<IntPtr, string> trustedKeys, out string detail)
        {
            detail = "registered=none";
            List<string> selectable = SelectionKeys(out string listDetail);
            if (selectable.Count == 0)
            {
                detail = "registered=skipped (no selectable rundown is registered: " + listDetail + ")";
                return 0;
            }

            int added = 0, scanned = 0, unlisted = 0, noRoundTrip = 0;
            try
            {
                Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<RundownDataBlock> all =
                    GameData.GameDataBlockBase<RundownDataBlock>.GetAllBlocks();
                if (all == null)
                {
                    detail = "registered=unavailable (the data-block table returned null)";
                    return 0;
                }
                scanned = all.Length;
                for (int i = 0; i < scanned; i++)
                {
                    RundownDataBlock block = null;
                    try { block = all[i]; } catch (Exception) { block = null; }
                    if (block == null || block.WasCollected) continue;

                    string key = null;
                    if (trustedKeys.TryGetValue(block.Pointer, out string trusted) && !string.IsNullOrEmpty(trusted))
                    {
                        key = trusted;
                    }
                    if (key == null)
                    {
                        try { key = RundownManager.GetLocalRundownKey(block); } catch (Exception) { key = null; }
                    }
                    if (string.IsNullOrEmpty(key))
                    {
                        try { key = RundownManager.GetLocalRundownKey(block.persistentID); }
                        catch (Exception) { key = null; }
                    }
                    if (string.IsNullOrEmpty(key) || !selectable.Contains(key))
                    {
                        unlisted++;                      // not on the game's selectable list
                        continue;
                    }
                    if (!RoundTrips(key, block))
                    {
                        noRoundTrip++;                   // the game does not map that key back to this block
                        continue;
                    }

                    if (!trustedKeys.ContainsKey(block.Pointer)) trustedKeys[block.Pointer] = key;
                    if (seen.Add(block.Pointer))
                    {
                        blocks.Add(block);
                        added++;
                    }
                }
                detail = "registered=" + scanned + " selectable=" + selectable.Count + " added=" + added
                         + " unlisted=" + unlisted + " noRoundTrip=" + noRoundTrip + " (" + listDetail + ")";
            }
            catch (Exception error)
            {
                detail = "registered=unavailable (" + error.GetType().Name + ")";
                Plugin.WarnOnce("rundown-registered", error);
            }
            return added;
        }

        /// <summary>
        /// True when the game itself maps <paramref name="key"/> back to <paramref name="block"/>: through the rundown
        /// block lookup, or through the local-key/persistentID pair. Both directions are the game's, not ours.
        /// </summary>
        private static bool RoundTrips(string key, RundownDataBlock block)
        {
            if (string.IsNullOrEmpty(key) || block == null) return false;
            IntPtr wanted = block.Pointer;
            try
            {
                if (RundownManager.TryGetRundownDataBlock(key, out RundownDataBlock back) &&
                    back != null && back.Pointer == wanted)
                {
                    return true;
                }
            }
            catch (Exception) { }
            try
            {
                if (RundownManager.TryGetIdFromLocalRundownKey(key, out uint id) && id == block.persistentID)
                {
                    return true;
                }
            }
            catch (Exception) { }
            return false;
        }


        /// <summary>
        /// Resolves one of the game's own rundown keys (from a rundown-selection button or an expedition icon) to the
        /// block, through <c>RundownManager.TryGetRundownDataBlock</c>. This is the legal way to get a playable pool
        /// before the parsed dictionary exists (main menu / first open of the page): the key comes from the page the
        /// game itself drew, and the game resolves it - no key is invented and nothing is written.
        ///
        /// The pair <b>key ↔ block</b> is remembered here: a block that the game just resolved from a ring key is
        /// authoritative, and re-deriving its key afterwards (a second <see cref="ResolveBlockKey"/> pass that can
        /// fail or disagree) must never drop or rename it. That second pass is exactly how a ring-resolved block used
        /// to end up in <c>skippedNoKey</c>.
        /// </summary>
        private static int AddByKey(List<RundownDataBlock> blocks, HashSet<IntPtr> seen, string key,
            Dictionary<IntPtr, string> trustedKeys)
        {
            if (string.IsNullOrEmpty(key)) return 0;
            try
            {
                if (!RundownManager.TryGetRundownDataBlock(key, out RundownDataBlock block)) return 0;
                if (block == null) return 0;
                int added = 0;
                if (seen.Add(block.Pointer))
                {
                    blocks.Add(block);
                    added = 1;
                }
                // Remembered even when the block was already listed (parsed set / page block): the pairing is evidence.
                if (!trustedKeys.ContainsKey(block.Pointer)) trustedKeys[block.Pointer] = key;
                return added;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-keyed-" + key, error);
                return 0;
            }
        }

        /// <summary>
        /// The rundown key is never derived from a display name or a pointer. It comes from the game's own selection
        /// data: the page's expedition icons carry <c>RundownKey</c>, the active rundown exposes
        /// <c>ActiveRundownKey</c>, and a local progressive rundown has <c>GetLocalRundownKey(persistentID)</c>.
        /// When none of them answers, the block is skipped (no key is invented).
        /// </summary>
        private static string ResolveBlockKey(RundownDataBlock block, out string source)
        {
            source = "none";
            if (block == null) return null;

            // (a) the rundown page's own expedition icons: icon.RundownKey + icon.DataBlock.
            try
            {
                MainMenuGuiLayer layer = MainMenuGuiLayer.Current;
                CM_PageRundown_New page = layer == null ? null : layer.PageRundownNew;
                var icons = page == null ? null : page.m_expIconsAll;
                if (icons != null)
                {
                    for (int i = 0; i < icons.Count; i++)
                    {
                        CM_ExpeditionIcon_New icon = icons[i];
                        if (icon == null) continue;
                        string iconKey = icon.RundownKey;
                        if (string.IsNullOrEmpty(iconKey)) continue;
                        ExpeditionInTierData data = icon.DataBlock;
                        if (data == null || !ContainsExpedition(block, data)) continue;
                        source = "page icon";
                        return iconKey;
                    }
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-key-icon", error);
            }

            // (b) this block is the rundown the game is currently playing.
            try
            {
                string activeKey = RundownManager.ActiveRundownKey;
                if (!string.IsNullOrEmpty(activeKey) && HoldsActiveExpedition(block))
                {
                    source = "ActiveRundownKey";
                    return activeKey;
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-key-active", error);
            }

            // (c) the game's own local-rundown key builder for a local progressive rundown.
            try
            {
                uint id = block.persistentID;
                if (id != 0)
                {
                    string localKey = RundownManager.GetLocalRundownKey(id);
                    if (!string.IsNullOrEmpty(localKey))
                    {
                        source = "GetLocalRundownKey(" + id + ")";
                        return localKey;
                    }
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-key-local", error);
            }

            return null;
        }

        /// <summary>True when one of the block's tier rows is the very object the icon points at.</summary>
        /// <summary>
        /// True when this block's own tier rows contain that exact native object. The applier uses it instead of the raw
        /// (tier, index) pair: the catalog calibrates a per-block index bias, so arithmetic on the index is not evidence.
        /// </summary>
        internal static bool HoldsExpedition(RundownDataBlock block, ExpeditionInTierData data)
        {
            return ContainsExpedition(block, data);
        }

        private static bool ContainsExpedition(RundownDataBlock block, ExpeditionInTierData data)
        {
            if (block == null || data == null) return false;
            IntPtr wanted;
            try { wanted = data.Pointer; }
            catch (Exception) { return false; }
            if (wanted == IntPtr.Zero) return false;
            for (int t = 0; t < Tiers.Length; t++)
            {
                var rows = TierRows(block, Tiers[t]);
                if (rows == null) continue;
                int count;
                try { count = rows.Count; }
                catch (Exception) { continue; }
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        ExpeditionInTierData row = rows[i];
                        if (row != null && row.Pointer == wanted) return true;
                    }
                    catch (Exception) { }
                }
            }
            return false;
        }

        private static Il2CppSystem.Collections.Generic.List<ExpeditionInTierData> TierRows(
            RundownDataBlock block, eRundownTier tier)
        {
            try
            {
                switch (tier)
                {
                    case eRundownTier.TierA: return block.TierA;
                    case eRundownTier.TierB: return block.TierB;
                    case eRundownTier.TierC: return block.TierC;
                    case eRundownTier.TierD: return block.TierD;
                    case eRundownTier.TierE: return block.TierE;
                    default: return null;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// True when the live active expedition is resolved by this block (tier + index + layout). The object identity is
        /// the fast path; a fresh <c>ExpeditionInTierData</c> built by the native selection still matches by layout id,
        /// which is what keeps a cross-rundown switch confirmable.
        /// </summary>
        internal static bool HoldsActiveExpedition(RundownDataBlock block)
        {
            try
            {
                pActiveExpedition active = RundownManager.GetActiveExpeditionData();
                ExpeditionInTierData live = RundownManager.ActiveExpedition;
                if (live == null) return false;
                ExpeditionInTierData probe = Lookup(block, active.tier, active.expeditionIndex);
                if (probe == null) return false;
                return probe.Pointer == live.Pointer || probe.LevelLayoutData == live.LevelLayoutData;
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("rundown-key-holds", error);
                return false;
            }
        }

        /// <summary>
        /// True when this block is the rundown the session is really running. Progression data is per rundown, so this
        /// is what decides whether the "current rundown" progression overload may be used for the block's rows.
        /// </summary>
        private static bool IsCurrentRundown(RundownDataBlock block, string key)
        {
            try
            {
                string active = RundownManager.ActiveRundownKey;
                if (!string.IsNullOrEmpty(active) && !string.IsNullOrEmpty(key))
                {
                    return string.Equals(active, key, StringComparison.Ordinal);
                }
                return HoldsActiveExpedition(block);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Diagnostics only (log text); never used as a key.</summary>
        private static string BlockLabel(RundownDataBlock block)
        {
            try
            {
                string name = block == null ? null : block.name;
                if (!string.IsNullOrEmpty(name)) return name;
            }
            catch (Exception) { }
            try { return "ptr:0x" + (block == null ? 0 : block.Pointer.ToInt64()).ToString("X"); }
            catch (Exception) { return "block"; }
        }

        private static string ActiveKeyForLog()
        {
            try
            {
                string key = RundownManager.ActiveRundownKey;
                return string.IsNullOrEmpty(key) ? "<none>" : key;
            }
            catch (Exception)
            {
                return "<unreadable>";
            }
        }

        /// <summary>
        /// Calibrates the native lookup's index base against this block's own rows (0 / +1 / -1). Returns null when
        /// no bias matches anything, which means the check is unavailable for this block (logged, rows kept).
        /// </summary>
        private static int? CalibrateBias(RundownDataBlock block, string key)
        {
            int[] biases = { 0, 1, -1 };
            int bestBias = 0;
            int bestMatches = 0;
            foreach (int bias in biases)
            {
                int matches = CountMatches(block, eRundownTier.TierA, block.TierA, bias, 8);
                matches += CountMatches(block, eRundownTier.TierB, block.TierB, bias, 8);
                matches += CountMatches(block, eRundownTier.TierC, block.TierC, bias, 8);
                matches += CountMatches(block, eRundownTier.TierD, block.TierD, bias, 8);
                matches += CountMatches(block, eRundownTier.TierE, block.TierE, bias, 8);
                if (matches > bestMatches)
                {
                    bestMatches = matches;
                    bestBias = bias;
                }
            }
            if (bestMatches <= 0)
            {
                Plugin.LogInfoOnce("index-bias-unknown-" + key,
                    "rundown '" + key + "': native GetExpeditionData did not match any row with bias 0/+1/-1;"
                    + " the per-row index check is skipped for this block");
                return null;
            }
            Plugin.LogInfo("rundown '" + key + "': native index bias=" + bestBias + " (" + bestMatches + " rows matched)");
            return bestBias;
        }

        private static int CountMatches(RundownDataBlock block, eRundownTier tier,
            Il2CppSystem.Collections.Generic.List<ExpeditionInTierData> rows, int bias, int max)
        {
            if (rows == null) return 0;
            int count;
            try { count = rows.Count; }
            catch (Exception) { return 0; }
            int matches = 0;
            int limit = Math.Min(count, max);
            for (int i = 0; i < limit; i++)
            {
                ExpeditionInTierData row;
                try { row = rows[i]; }
                catch (Exception) { continue; }
                if (row == null) continue;
                ExpeditionInTierData native = Lookup(block, tier, i + bias);
                if (native == null) continue;
                uint layout;
                uint nativeLayout;
                try
                {
                    layout = row.LevelLayoutData;
                    nativeLayout = native.LevelLayoutData;
                }
                catch (Exception) { continue; }
                if (layout != 0 && layout == nativeLayout) matches++;
            }
            return matches;
        }

        private static ExpeditionInTierData Lookup(RundownDataBlock block, eRundownTier tier, int index)
        {
            if (block == null || index < 0) return null;
            try
            {
                return block.GetExpeditionData(tier, index);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("expedition-lookup-" + tier, error);
                return null;
            }
        }

        private static void Collect(RundownDataBlock block,
            Il2CppSystem.Collections.Generic.List<ExpeditionInTierData> tierData,
            eRundownTier tier, string rundownKey, List<RawLevel> raw, Tally tally, int bias)
        {
            if (tierData == null) return;
            int count;
            try { count = tierData.Count; }
            catch (Exception error) { Plugin.WarnOnce("tier-count", error); return; }
            if (count <= 0) return;
            tally.Tiers++;

            // The game's own unlock decision. The rows come back per tier with their own data object, tier and
            // expIndex, so the pairing is verified instead of assumed:
            //   * the native object pointer is the primary key (unambiguous);
            //   * (tier, expIndex) is used only when the block's own GetExpeditionData(tier, expIndex) resolves to the
            //     SAME row - the only proof that a row's expIndex lives in this tier's index space;
            //   * anything else is not guessed here (see the conservative fallback below).
            var unlockByPointer = new Dictionary<IntPtr, bool>();
            var unlockByIndex = new Dictionary<int, bool>();
            int unlockRows = 0, unlockIndexUnverified = 0;
            try
            {
                Il2CppSystem.Collections.Generic.List<RundownManager.ExpWithProgData> unlock =
                    RundownManager.CreateUnlockDatas(tierData, tier);
                if (unlock != null)
                {
                    for (int i = 0; i < unlock.Count; i++)
                    {
                        RundownManager.ExpWithProgData row = unlock[i];
                        if (row == null) continue;
                        unlockRows++;
                        ExpeditionInTierData rowData = null;
                        try { rowData = row.data; } catch (Exception) { }
                        if (rowData != null && !unlockByPointer.ContainsKey(rowData.Pointer))
                        {
                            unlockByPointer[rowData.Pointer] = row.isUnlocked;
                        }

                        int rowIndex;
                        bool sameTier;
                        try
                        {
                            rowIndex = row.expIndex;
                            sameTier = row.tier == tier;
                        }
                        catch (Exception)
                        {
                            rowIndex = -1;
                            sameTier = false;
                        }
                        if (!sameTier || rowIndex < 0 || rowData == null) continue;
                        ExpeditionInTierData native = Lookup(block, tier, rowIndex);
                        bool sameRow = native != null && (native.Pointer == rowData.Pointer ||
                            (rowData.LevelLayoutData != 0 && native.LevelLayoutData == rowData.LevelLayoutData));
                        if (!sameRow)
                        {
                            // expIndex does not resolve to this row in this block: never key by it.
                            unlockIndexUnverified++;
                            continue;
                        }
                        unlockByIndex[rowIndex] = row.isUnlocked;
                    }
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("unlock-datas-" + tier, error);
            }
            tally.UnlockRows += unlockRows;

            // Progression data is per rundown. The "current rundown" overload is only valid for the rundown the session
            // is actually running; another block uses the per-rundown overload, and when neither answers that row is
            // treated as locked instead of borrowing the current rundown's progression (that would unlock the wrong
            // rows silently).
            RundownManager.RundownProgData progress = default;
            bool haveProgress = false;
            bool currentRundown = IsCurrentRundown(block, rundownKey);
            try
            {
                haveProgress = currentRundown
                    ? RundownManager.TryGetAggregatedProgressionDataForCurrentRundown(out progress)
                    : RundownManager.TryGetAggregatedProgressionDataForRundown(block.persistentID,
                        RundownManager.RundownProgression, out progress);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("progression-data", error);
            }
            int confirmed = 0, rejected = 0, merged = 0;
            for (int index = 0; index < count; index++)
            {
                ExpeditionInTierData data;
                try { data = tierData[index]; }
                catch (Exception error) { Plugin.WarnOnce("tier-row", error); continue; }
                if (data == null) continue;
                tally.Rows++;

                bool unlocked;
                if (unlockByPointer.TryGetValue(data.Pointer, out bool fromPointer)) unlocked = fromPointer;
                else if (unlockByIndex.TryGetValue(index, out bool fromGame)) unlocked = fromGame;
                else
                {
                    merged++;
                    unlocked = false;
                    if (haveProgress)
                    {
                        try { unlocked = RundownManager.CheckExpeditionUnlocked(data, tier, progress); }
                        catch (Exception error) { Plugin.WarnOnce("unlock-check", error); }
                    }
                    // Neither the per-row unlock row nor this rundown's progression answered for this row: it is
                    // treated as locked and counted, so the boundary is visible instead of guessed away.
                    if (!haveProgress || !unlocked) tally.UnverifiedLocked++;
                }

                RawLevel level = Make(data, rundownKey, (int)tier, index, unlocked);

                {
                    ExpeditionInTierData native = Lookup(block, tier, index + bias);
                    bool ok = native != null && level.LevelLayoutData != 0 &&
                              (native.Pointer == data.Pointer || native.LevelLayoutData == level.LevelLayoutData);
                    level.NativeIndexConfirmed = ok;
                    if (ok) confirmed++;
                    else rejected++;
                }

                raw.Add(level);
                LevelRefs.Remember(level.Id, data);
            }

            tally.NativeConfirmed += confirmed;
            tally.NativeRejected += rejected;
            tally.Merged += merged;
            tally.UnlockIndexUnverified += unlockIndexUnverified;

            if (rejected > 0)
            {
                Plugin.WarnOnce("index-check-" + tier + "-" + rundownKey, new InvalidOperationException(
                    rundownKey + " " + tier + ": " + rejected + " of " + count
                    + " rows were dropped as DropReason.IndexMismatch - the native index lookup disagreed with the"
                    + " row's own index; this is not the availability filter (Disabled / locked / single-player /"
                    + " hidden / tier), which reports its own drop reason"));
            }
        }

        private static RawLevel Make(ExpeditionInTierData data, string rundownKey, int tier, int index, bool unlocked)
        {
            var level = new RawLevel
            {
                Id = LevelCatalog.ComposeId(rundownKey, tier, index),
                RundownKey = rundownKey,
                Tier = tier,
                Index = index,
                Enabled = true,
                Unlocked = unlocked,
            };
            if (data == null) return level;

            try
            {
                level.LevelLayoutData = data.LevelLayoutData;
                level.Enabled = data.Enabled;
                level.HideOnLocked = data.HideOnLocked;
                level.IsSinglePlayer = data.IsSinglePlayer;
                DescriptiveData descriptive = data.Descriptive;
                if (descriptive != null)
                {
                    level.PublicName = descriptive.PublicName;
                    level.Prefix = descriptive.Prefix;
                    level.SkipNumberInName = descriptive.SkipExpNumberInName;
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("expedition-fields", error);
            }
            return level;
        }

        /// <summary>Counts for the log line, so "why is that level missing" is answerable from the log alone.</summary>
        private sealed class Tally
        {
            public int Blocks;
            public int Tiers;
            public int Rows;
            public int UnlockRows;
            /// <summary>Unlock rows whose (tier, expIndex) did not resolve to that same row in this block.</summary>
            public int UnlockIndexUnverified;
            /// <summary>Rows whose unlock could not be verified for this rundown (treated as locked).</summary>
            public int UnverifiedLocked;
            public int Merged;
            public int NativeConfirmed;
            public int NativeRejected;
            public int SkippedNoKey;
            public int SkippedNoIndex;

            public override string ToString()
            {
                return "blocks=" + Blocks + " tiers=" + Tiers + " rows=" + Rows + " unlockRows=" + UnlockRows
                       + " mergedByIndex=" + Merged + " unlockIndexUnverified=" + UnlockIndexUnverified
                       + " unverifiedLocked=" + UnverifiedLocked + " nativeConfirmed=" + NativeConfirmed
                       + " nativeRejected=" + NativeRejected + " skippedNoKey=" + SkippedNoKey
                       + " skippedNoIndex=" + SkippedNoIndex;
            }
        }
    }
}
