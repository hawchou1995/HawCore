using System;
using System.Collections.Generic;
using CellMenu;
using RandomLevel.Core;

namespace HawChow.RandomLevel
{
    /// <summary>
    /// One press, start to finish: re-read the state, re-check the white list, decide the sector scope, build the
    /// pool, draw from the bag, apply through the game's own handlers, and only then record history.
    ///
    /// The press is <b>bounded and stepped</b>, because the game answers asynchronously and sometimes not in this
    /// frame at all:
    /// <list type="number">
    /// <item>the drawn level's sector is the one the page shows: the ordinary route runs in the press frame (the
    /// game's own change-expedition handler in a hosted lobby, its own expedition icon without a lobby);</item>
    /// <item>otherwise (the "选择行动" selection page, or another sector than the drawn one): the game's own
    /// rundown-selection button is invoked <b>once</b> for the wanted sector, and the press waits, bounded, for the
    /// page to show that sector and to draw the target's icon - the decision is
    /// <see cref="SectorFlowPolicy"/>, the deadline is <see cref="SectorBudgetSeconds"/>;</item>
    /// <item>the native handler is invoked only while the budget is still available (<see cref="SectorFlowPolicy.MayInvoke"/>),
    /// so a press that finally became ready long after the click never changes the room;</item>
    /// <item>the outcome is confirmed by reading the game back. History is written only for a confirmed change.</item>
    /// </list>
    ///
    /// Every give-up path (switch off, white list closed, host change, time budget, a manual sector choice by the
    /// player) leaves the game untouched, puts the level back at the head of the bag and writes nothing.
    /// </summary>
    internal static class Picker
    {
        /// <summary>How long a press may wait for the sector/icon stage (native confirmation has its own deadline).</summary>
        internal const float SectorBudgetSeconds = 6f;

        private static readonly PressGate Gate = new PressGate();
        private static readonly ShuffleBag Bag = new ShuffleBag();
        private static LevelHistory _history;

        /// <summary>The press waiting for the game, or null.</summary>
        private static Pending _pending;

        /// <summary>
        /// How long the mod waits for the game to report the room it started (the host call itself is native).
        /// </summary>
        internal const float LobbyNewDeadlineSeconds = 15f;

        /// <summary>
        /// How long the room step waits for the expedition window to still show the confirmed level and to draw its own
        /// host button. The icon handler returns while the window is still being filled in, so the button can be one or
        /// two frames late; a window that never draws it is a real "no room" and is reported as such when the budget
        /// runs out. Nothing is invoked twice: the press happens once, at the moment the button is really there.
        /// </summary>
        internal const float HostReadySeconds = 8f;

        /// <summary>
        /// How long "the rundown page cannot be read" is treated as a scene rebuild instead of a leave. The menu layer
        /// and the page object are destroyed and rebuilt during a page change, so a frame or two of nulls is normal;
        /// only the menu's page field naming another page cancels immediately (see <see cref="PageGracePolicy"/>).
        /// </summary>
        internal const float PageGraceSeconds = 1f;

        /// <summary>
        /// One bounded room-creation attempt, started by a confirmed preview with no lobby: wait for the window's own
        /// host button (bounded), press it exactly once, then wait (bounded) for <c>SNet</c> to report this player as
        /// the host. Null when nothing is being started.
        /// </summary>
        private static Hosting _hosting;

        /// <summary>One room-creation attempt (see <see cref="StartHosting"/>).</summary>
        private sealed class Hosting
        {
            /// <summary>The level the window must still show; a manual pick or a page change cancels the room.</summary>
            public PlayableLevel Target;
            public string TargetId;
            public string Label;
            public EntryPoint Point;
            /// <summary>The confirmation text of the preview that opened this attempt (log only).</summary>
            public string Applied;
            /// <summary>The press's own pool/source tail (log only).</summary>
            public string Tail;
            /// <summary>True once the native host button was invoked; it is never invoked a second time.</summary>
            public bool Pressed;
            /// <summary>Deadline for "the window draws its own host button".</summary>
            public float WaitDeadline;
            /// <summary>Deadline for "SNet reports this player as the host", set when the button is pressed.</summary>
            public float LobbyDeadline;
            /// <summary>
            /// The Steam lobby id of the room this press produced, captured the first time it is readable. Success
            /// requires it (<see cref="HostPolicy"/>): a host flag without a readable room id is not a room this press
            /// can claim, and a DIFFERENT readable room is a cancel. A missing host flag on the frame the id first
            /// appears is not a cancelled room - see <see cref="HostConfirmed"/>.
            /// </summary>
            public ulong RoomId;
            /// <summary>
            /// True once this player was seen as the host of the room this press produced, from one frame that read the
            /// room id, the lobby flag and the host flag together. The room id alone is NOT that proof: the native
            /// CreateLobbyAndSelectExpedition publishes the id before SNet propagates IsMaster (1.0.4 rev6 Survival),
            /// so a first frame that carries the id and still says "not master" is a transition, not a lost room.
            /// </summary>
            public bool HostConfirmed;
            /// <summary>
            /// When the rundown page (or its expedition window) first became unreadable, so a scene rebuild is told
            /// apart from a real leave; 0 while the screen is readable.
            /// </summary>
            public float PageUnknownSince;
            /// <summary>The last caption written to the button, so a waiting frame does not rewrite it.</summary>
            public string LastCaption;
        }

        private sealed class Pending
        {
            public PlayableLevel Target;
            public string TargetSector;
            /// <summary>The sector we asked the game to show, or null while nothing was invoked.</summary>
            public string RequestedSector;
            /// <summary>
            /// The sector the page showed when the press started (page evidence only: the block it draws or the ring
            /// it marked as used - never the lobby's authoritative rundown). This is the baseline a manual sector
            /// choice is detected against; our own request can never be evidence, because it always writes the target.
            /// </summary>
            public string StartedSector;
            /// <summary>True once the page's own "select rundown" affordance was invoked (at most once per press).</summary>
            public bool OpenedSelection;
            /// <summary>The catalog options this press was opened with (the cold-start draw builds the same pool).</summary>
            public LevelCatalog.Options Options;
            /// <summary>The page sector this press saw last (detects a hand-made change even before any request).</summary>
            public string LastSector;
            /// <summary>True while the press is still bringing a sector onto the page (no level drawn yet).</summary>
            public bool ColdStart;
            /// <summary>True once a native handler (sector / icon / change) was invoked; the applier confirms from here.</summary>
            public bool Invoked;
            public EntryPoint Point;
            public int Pool;
            public string Source;
            public float Started;
            public bool StartedInLobby;
            public bool StartedAsMaster;
            /// <summary>Caption already shown for the waiting stage, so it is not rewritten every frame.</summary>
            public string WaitingCaption;
        }

        public static LevelHistory History => _history ?? (_history = LoadHistory());

        /// <summary>
        /// Called from every native button. Never throws into the game's UI dispatch. <paramref name="feedback"/> is
        /// a short caption for the button itself (null when the press was accepted and nothing needs saying).
        /// </summary>
        public static void Press(EntryPoint point, out string feedback)
        {
            feedback = null;
            if (!Gate.TryEnter())
            {
                Plugin.LogInfo("press ignored: the previous press is still being applied");
                feedback = "正在处理…";
                return;
            }
            try
            {
                feedback = PressCore(point);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("press", error);
                feedback = "更改失败";
            }
            finally
            {
                Gate.Exit();
                // The state may have changed under us (lobby gone, level loading); re-apply the white list.
                Entries.Refresh();
            }
        }

        private static string PressCore(EntryPoint point)
        {
            // Apply anything the config watcher queued (a press always sees the newest cfg).
            MainThreadQueue.Drain();
            Plugin.ReloadConfig();
            if (!Plugin.Switches.Wants(point))
            {
                Plugin.LogInfo("press refused (" + point + "): switched off in " + Plugin.ConfigPath
                               + " [" + Plugin.Switches + "]");
                return "已关闭";
            }

            if (_pending != null || LevelApplier.Busy || _hosting != null)
            {
                // The game has not answered the previous command yet - or the room it was asked to create is still being
                // created - so a second press would run the whole sequence again (a second preview, a second host call).
                string what = _hosting != null
                    ? "the room for '" + _hosting.Label + "' is still being created"
                    : (LevelApplier.PendingId ?? _pending?.Target?.Id) + " is still being confirmed by the game";
                Plugin.LogInfo("press refused (" + point + "): " + what);
                return _hosting != null ? "正在创建大厅…" : "正在确认…";
            }

            EntryState state = GameStateProbe.Read();
            if (!EntryPolicy.MayPress(point, state, out string reason))
            {
                Plugin.LogInfo("press refused (" + point + "): " + reason + " [" + state + "]");
                return state.InLobby && !state.IsMaster ? "仅房主可更改行动" : "现在无法更改";
            }

            var options = new LevelCatalog.Options
            {
                Tiers = Plugin.Tiers.Value,
                IncludeLocked = Plugin.IncludeLocked.Value,
                IncludeSinglePlayer = Plugin.IncludeSinglePlayer.Value,
                InLobby = state.InLobby,
            };

            List<PlayableLevel> merged = LevelSource.EnumerateSectors(options,
                out List<LevelSource.SectorPool> sectors, out string sourceDetail);
            List<SectorCandidate> candidates = LevelSource.Candidates(sectors);

            // The sector the game itself reports. It is final when it exists: a map or a lobby that is already on a
            // sector is never silently moved to another one, even when that sector has nothing playable right now.
            string current = LevelSource.CurrentSector(out string evidence);
            if (!string.IsNullOrEmpty(current)) SectorMemory.Trust(current, "reported by the game (" + evidence + ")", LevelSource.KnowsSector(current));

            SectorResolution scope = SectorScopePolicy.Resolve(Plugin.ScopeMode, current, SectorMemory.Trusted,
                candidates);
            string scopeText = SectorScopePolicy.Describe(scope, candidates);
            if (!string.IsNullOrEmpty(current)) scopeText += " current=" + current + " (" + evidence + ")";

            if (merged.Count == 0 && !state.InLobby)
            {
                // A map is a committed view of one sector: an empty pool there is reported, never "solved" by silently
                // switching the page to another sector behind the player's back.
                if (LevelSource.PageStage() == "map")
                {
                    Plugin.LogInfo("press refused (" + point + "): the map of '" + (current ?? "<none>")
                                   + "' has no playable level and a map is not switched [" + sourceDetail + "] "
                                   + scopeText);
                    return "无可用行动数据";
                }
                // No parsed rundown block at all - the real 1.0.3 log says exactly this ("parsed=0 page=-"). Refusing
                // here would be final and the button would look dead, so the press first brings one sector the page
                // really draws onto the page (the game's own ring), then builds the pool and draws inside it.
                List<string> rings = LevelSource.Rings(out string ringDetail);
                if (rings.Count == 0)
                {
                    Plugin.LogInfo("press refused (" + point + "): no playable level and no drawn sector ring ["
                                   + sourceDetail + "] [" + ringDetail + "] " + scopeText);
                    return "无可用行动数据";
                }
                return StartColdStart(point, state, options, rings, ringDetail, sourceDetail, scopeText);
            }
            if (merged.Count == 0)
            {
                Plugin.LogInfo("press refused (" + point + "): no playable level ["
                               + sourceDetail + "] " + scopeText);
                return "无可用行动数据";
            }
            if (!scope.Usable)
            {
                // A sector the game already selected but which has no playable row is reported honestly instead of
                // being replaced by another sector.
                Plugin.LogInfo("press refused (" + point + "): the selected sector has no playable level ["
                               + sourceDetail + "] " + scopeText);
                return "无可用行动数据";
            }

            List<PlayableLevel> pool = SectorScopePolicy.Apply(merged, scope);
            if (Plugin.ScopeMode == PoolScope.All)
            {
                // All merges every sector the catalog really holds - and says out loud which drawn rings it could not
                // include yet, so "All" is never passed off as complete while a sector is simply not parsed.
                List<string> allRings = LevelSource.Rings(out string ringDetail);
                var unparsed = new List<string>();
                for (int i = 0; i < allRings.Count; i++)
                {
                    string ring = allRings[i];
                    bool inCatalog = false;
                    for (int c = 0; c < candidates.Count; c++)
                    {
                        SectorCandidate candidate = candidates[c];
                        if (candidate == null) continue;
                        if (!string.Equals(candidate.Key, ring, StringComparison.Ordinal)) continue;
                        // The catalog holds this sector - even when it has no playable row right now. That is a known
                        // empty sector, not an unread one, and it must not stand in for "not parsed yet".
                        inCatalog = true;
                        break;
                    }
                    if (!inCatalog) unparsed.Add(ring);
                }
                if (unparsed.Count > 0)
                {
                    // "All" is not allowed to pretend the known sectors are everything. While a drawn ring has no
                    // readable rundown, this press gives it a non-zero chance: the same press, the same budget, the
                    // game's own ring - and then the catalog is re-read with that sector's block in it.
                    float roll = 1f;
                    try { roll = UnityEngine.Random.value; } catch (Exception) { roll = 1f; }
                    string materialise = null;
                    int pick = -1;
                    if (!state.InLobby && SectorScopePolicy.ShouldMaterialize(unparsed.Count, pool.Count, roll))
                    {
                        // Every unread ring gets a non-zero chance - never the first one by default.
                        try { pick = UnityEngine.Random.Range(0, unparsed.Count); } catch (Exception) { pick = 0; }
                        if (pick < 0 || pick >= unparsed.Count) pick = 0;
                        materialise = unparsed[pick];
                    }
                    Plugin.LogInfo("press scope (All): merged " + pool.Count + " playable level(s) from the sectors the"
                                   + " catalog already holds [" + scopeText + "]; drawn but not in the catalog yet: ["
                                   + string.Join(",", unparsed.ToArray()) + "] (ringDetail=" + ringDetail + ") roll="
                                   + roll.ToString("0.###") + " -> "
                                   + (materialise == null
                                       ? "draw from the known pool now"
                                       : "materialise '" + materialise + "' (pick " + pick + " of " + unparsed.Count + ")"));
                    if (materialise != null)
                    {
                        // Same press: hand over to the bounded sector step for that ring (it re-reads and re-draws).
                        return StartColdStart(point, state, options, new List<string> { materialise }, ringDetail,
                            sourceDetail, scopeText);
                    }
                }
            }
            if (pool.Count == 0)
            {
                Plugin.LogInfo("press refused (" + point + "): the sector scope left nothing playable [" + sourceDetail
                               + "] " + scopeText);
                return "无可用行动数据";
            }

            var ids = new List<string>(pool.Count);
            for (int i = 0; i < pool.Count; i++) ids.Add(pool[i].Id);

            LevelHistory history = History;
            string picked = Bag.Next(ids, history.Entries, Plugin.AvoidRecent.Value, avoidRepeats: true);
            PlayableLevel target = pool.Find(candidate => candidate.Id == picked);
            if (target == null)
            {
                Plugin.LogInfo("press refused (" + point + "): bag handed out an id that is not in the pool: " + picked);
                return "抽取失败";
            }

            string targetSector = LevelSource.SectorOf(sectors, target.Id) ?? target.RundownKey;
            string tail = " pool=" + pool.Count + " remaining=" + Bag.Remaining + " source=[" + sourceDetail + "] "
                          + scopeText + " targetSector=" + (string.IsNullOrEmpty(targetSector) ? "<none>" : targetSector);

            string pageSector = LevelSource.PageSector(out string pageEvidence);
            tail += " pageAtStart=" + Describe(pageSector, pageEvidence);

            var pending = new Pending
            {
                Target = target,
                TargetSector = targetSector,
                Point = point,
                Pool = pool.Count,
                Source = sourceDetail + " " + scopeText,
                Started = Now(),
                StartedInLobby = state.InLobby,
                StartedAsMaster = state.IsMaster,
                StartedSector = pageSector,
                Options = options,
            };

            // The press frame and every later frame answer through the same bounded machine, so a route can never
            // behave differently depending on which frame asked: a hosted lobby changes the room in place, an already
            // drawn icon selects the level now (1.0.3 early success), a cross-sector preview waits, bounded, for the
            // page to show the target sector and to draw that level's icon.
            _pending = pending;
            SectorAction action;
            try
            {
                action = Step(pending, out string stepReason);
                if (action == SectorAction.Abandon)
                {
                    _pending = null;
                    Bag.Requeue(target.Id);
                    Plugin.LogInfo("press abandoned (" + point + "): " + stepReason + " (game untouched, level requeued)"
                                   + tail);
                    return "分区未就绪";
                }
                if (action == SectorAction.InvokeIcon || action == SectorAction.InvokeChange)
                {
                    if (!SectorFlowPolicy.MayInvoke(action, Now() - pending.Started, SectorBudgetSeconds,
                            out string late))
                    {
                        _pending = null;
                        Bag.Requeue(target.Id);
                        Plugin.LogInfo("press abandoned (" + point + "): " + late + " (game untouched, level requeued)"
                                       + tail);

                        return "分区未就绪";
                    }
                    Plugin.LogInfo("press step (" + point + "): " + stepReason);
                    return ApplyNow(pending, tail);
                }
            }
            catch (Exception error)
            {
                _pending = null;
                Bag.Requeue(target.Id);
                Plugin.WarnOnce("press-open", error);
                return "更改失败";
            }

            pending.WaitingCaption = action == SectorAction.InvokeSector
                ? "正在切换分区…"
                : "正在准备关卡…";
            return pending.WaitingCaption;
        }
        /// <summary>
        /// Cold start, first half: nothing is parsed yet, so <b>no level can be drawn</b>. The press picks one of the
        /// sector rings the page is really drawing (the one the page already shows when it has one, else the first in
        /// page order) and starts the bounded sector step; <see cref="DrawInSector"/> then draws the level as soon as
        /// the page reports that sector. Nothing is written, no lobby is created, and the choice is logged with the
        /// ring list so the log alone explains it.
        /// </summary>
        private static string StartColdStart(EntryPoint point, EntryState state, LevelCatalog.Options options,
            List<string> rings, string ringDetail, string sourceDetail, string scopeText)
        {
            string pageSector = LevelSource.PageSector(out string pageEvidence);
            string sector = null;
            string why = "none";
            string trusted = SectorMemory.Trusted;
            if (!string.IsNullOrEmpty(trusted) && rings.Contains(trusted))
            {
                sector = trusted;
                why = "the last trusted sector";
            }
            if (sector == null && !string.IsNullOrEmpty(pageSector) && rings.Contains(pageSector))
            {
                sector = pageSector;
                why = "the sector the page already shows";
            }
            if (sector == null && rings.Count > 0)
            {
                int pick;
                try { pick = UnityEngine.Random.Range(0, rings.Count); }
                catch (Exception) { pick = 0; }
                if (pick < 0 || pick >= rings.Count) pick = 0;
                sector = rings[pick];
                why = "a random eligible ring (" + pick + " of " + rings.Count + ")";
            }
            if (string.IsNullOrEmpty(sector))
            {
                Plugin.LogInfo("press refused (" + point + "): cold start has no usable sector ring [" + ringDetail
                               + "] " + scopeText);
                return "无可用行动数据";
            }

            var pending = new Pending
            {
                Target = null,
                TargetSector = sector,
                ColdStart = true,
                Point = point,
                Pool = 0,
                Source = sourceDetail + " " + scopeText,
                Started = Now(),
                StartedInLobby = state.InLobby,
                StartedAsMaster = state.IsMaster,
                StartedSector = pageSector,
                Options = options,
            };
            string tail = " cold-start=true sector='" + sector + "' (" + why + ") drawn=[" + string.Join(",", rings.ToArray())
                          + "] (" + ringDetail + ") pageAtStart=" + Describe(pageSector, pageEvidence)
                          + " source=[" + sourceDetail + "] " + scopeText;

            _pending = pending;
            SectorAction action;
            try
            {
                action = Step(pending, out string stepReason);
                if (action == SectorAction.Abandon)
                {
                    _pending = null;
                    Plugin.LogInfo("press abandoned (" + point + "): " + stepReason
                                   + " (game untouched, no level was drawn)" + tail);
                    return "分区未就绪";
                }
                Plugin.LogInfo("press step (" + point + "): " + stepReason + tail);
            }
            catch (Exception error)
            {
                _pending = null;
                Plugin.WarnOnce("press-cold-start", error);
                return "更改失败";
            }
            pending.WaitingCaption = "正在切换分区…";
            return pending.WaitingCaption;
        }

        /// <summary>
        /// Runs the sector/route decision for the pending press. Returns the decision; performs the one-shot native
        /// sector selection when the policy asks for it.
        /// </summary>
        private static SectorAction Step(Pending pending, out string reason)
        {
            reason = string.Empty;
            EntryState state;
            try { state = GameStateProbe.Read(); }
            catch (Exception error)
            {
                Plugin.WarnOnce("press-state", error);
                reason = "state unreadable";
                return SectorAction.Abandon;
            }

            bool stillAllowed = Plugin.Switches.Wants(pending.Point) &&
                                EntryPolicy.MayPress(pending.Point, state, out _);
            bool hostChanged = state.InLobby != pending.StartedInLobby ||
                               (pending.StartedAsMaster && !state.IsMaster);

            // Page evidence only (the block the page draws / the ring the page marked as used), never the lobby's
            // authoritative rundown: that one only changes after a change lands, so waiting on it would be a dead wait.
            string pageSector = LevelSource.PageSector(out string pageEvidence);

            // A sector the page moved to that nobody asked for is the player's own ring click. It is detected on every
            // step - also inside the window this mod opened itself (OpenedSelection) before any ring was pressed, where
            // the only signal is the page's own moving sector. A residual value from before the press equals
            // StartedSector and is never matched.
            bool manual = SectorFlowPolicy.IsManualChoice(pageSector, pending.LastSector, pending.StartedSector,
                pending.TargetSector);
            pending.LastSector = pageSector;
            if (manual)
            {
                reason = SectorFlowPolicy.ReasonManualSector;
                return SectorAction.Abandon;
            }

            // Cold start - no level has been drawn yet because there was no pool at all (the real log says
            // "parsed=0 page=-"). The press does NOT give up here: it first brings one sector the page really draws
            // onto the page through the game's own ring, and only after the page reports that sector does it build the
            // pool (the block is parsed by then) and draw inside it.
            if (pending.Target == null)
            {
                var cold = new SectorProgress(state.InLobby, pending.TargetSector, pageSector, pending.RequestedSector,
                    pending.StartedSector, false, Now() - pending.Started, SectorBudgetSeconds, stillAllowed,
                    hostChanged);
                SectorAction coldAction = SectorFlowPolicy.Decide(cold, out reason);
                if (coldAction == SectorAction.InvokeSector)
                {
                    return InvokeRing(pending, cold, pageSector, pageEvidence, out reason);
                }
                if (coldAction == SectorAction.WaitSector &&
                    SectorFlowPolicy.SameSector(pageSector, pending.TargetSector))
                {
                    // A ring marked used only means the press was accepted. The level can be drawn only once the page
                    // has PLACED that sector's block (that is what makes the catalog readable), so keep waiting for it.
                    string placed = LevelSource.PageBlockKey(out string blockEvidence);
                    if (!SectorFlowPolicy.SameSector(placed, pending.TargetSector))
                    {
                        reason = "waiting for the page to place the '" + pending.TargetSector + "' rundown block ("
                                 + blockEvidence + ")";
                        return SectorAction.WaitSector;
                    }
                    return DrawInSector(pending, placed, out reason);
                }
                return coldAction;
            }

            bool iconDrawn = !pending.Invoked && LevelApplier.TargetIconDrawn(pending.Target, out _);
            var progress = new SectorProgress(state.InLobby, pending.TargetSector, pageSector, pending.RequestedSector,
                pending.StartedSector, iconDrawn, Now() - pending.Started, SectorBudgetSeconds, stillAllowed,
                hostChanged);
            SectorAction action = SectorFlowPolicy.Decide(progress, out reason);
            if (action == SectorAction.InvokeSector)
            {
                return InvokeRing(pending, progress, pageSector, pageEvidence, out reason);
            }
            return action;
        }

        /// <summary>
        /// One sector step: press the game's own ring (only while it is drawn); otherwise press the page's own
        /// "选择行动" button once to open the selection stage, and wait (bounded) for the ring to be drawn.
        /// The call is never treated as its own result - the caller keeps observing the page.
        /// </summary>
        private static SectorAction InvokeRing(Pending pending, SectorProgress progress, string pageSector,
            string pageEvidence, out string reason)
        {
            string label = pending.Target != null
                ? pending.Target.ShortLabel
                : (string.IsNullOrEmpty(pending.TargetSector) ? "<none>" : pending.TargetSector);

            if (!SectorFlowPolicy.MayInvoke(SectorAction.InvokeSector, progress.Elapsed, progress.Budget,
                    out string late))
            {
                reason = late;
                return SectorAction.Abandon;
            }

            // The ring itself (the game's own rundown-selection button), pressed only while it is drawn.
            if (LevelApplier.TrySelectSector(pending.TargetSector, out string detail))
            {
                pending.RequestedSector = pending.TargetSector;
                Plugin.LogInfo("press step (" + pending.Point + "): " + detail + " [target=" + label
                               + " page=" + Describe(pageSector, pageEvidence) + "]");
                reason = SectorFlowPolicy.ReasonWaitingSector;
                return SectorAction.WaitSector;
            }

            // The page does not draw the ring in its current stage. Its own "选择行动" button is the native affordance
            // that opens the selection stage; it is invoked once, and only while it is drawn itself. From here the page
            // is walked by the bounded loop: the ring is pressed as soon as it is drawn.
            if (!pending.OpenedSelection && LevelApplier.TryOpenSelectionPage(out string opened))
            {
                pending.OpenedSelection = true;
                Plugin.LogInfo("press step (" + pending.Point + "): " + detail + "; " + opened + " [target=" + label
                               + " page=" + Describe(pageSector, pageEvidence) + "]");
                reason = SectorFlowPolicy.ReasonOpeningSelectionStage;
                return SectorAction.WaitSector;
            }

            if (pending.OpenedSelection)
            {
                // The selection stage was opened by us: wait for the ring, bounded by the press budget.
                if (!SectorFlowPolicy.MayInvoke(SectorAction.InvokeSector, progress.Elapsed, progress.Budget,
                        out string spent))
                {
                    reason = spent;
                    return SectorAction.Abandon;
                }
                reason = SectorFlowPolicy.ReasonWaitingSelectionStage;
                return SectorAction.WaitSector;
            }

            Plugin.LogInfo("press abandoned (" + pending.Point + "): could not switch sector: " + detail
                           + " [target=" + label + " page=" + Describe(pageSector, pageEvidence) + "]");
            reason = detail;
            return SectorAction.Abandon;
        }

        /// <summary>
        /// Cold start, second half: the page now shows <paramref name="sector"/>, so the rundown block is parsed and the
        /// pool can be built for real. The level is drawn from that sector only (the scope decision runs on the same
        /// pure policy), and a sector with nothing playable is reported instead of being replaced.
        /// </summary>
        private static SectorAction DrawInSector(Pending pending, string sector, out string reason)
        {
            reason = string.Empty;
            LevelCatalog.Options options = pending.Options;
            if (options == null)
            {
                reason = "no catalog options for the cold-start draw";
                return SectorAction.Abandon;
            }

            List<PlayableLevel> merged = LevelSource.EnumerateSectors(options,
                out List<LevelSource.SectorPool> sectors, out string detail);
            List<SectorCandidate> candidates = LevelSource.Candidates(sectors);

            // "The ring is marked used" and "the block is placed" are not the same as "this sector's rows are readable".
            // Until the catalog really holds rows for THIS sector, the press keeps waiting inside its own budget instead
            // of reading an unreadable sector as an empty one.
            bool rowsKnown = false;
            int rows = 0;
            for (int i = 0; i < sectors.Count; i++)
            {
                LevelSource.SectorPool entry = sectors[i];
                if (entry == null) continue;
                if (!string.Equals(entry.Key, sector, StringComparison.Ordinal)) continue;
                rowsKnown = true;
                rows = entry.Rows;
                break;
            }
            if (!rowsKnown || rows <= 0)
            {
                reason = "the '" + sector + "' rundown block is on the page but its rows are not readable yet ["
                         + detail + "]";
                return SectorAction.WaitSector;
            }

            // The press has already navigated the page onto this sector, so the draw stays inside it: merging other
            // sectors here would preview a level the page is not showing (Scope=All is narrowed for this press).
            SectorResolution scope = SectorScopePolicy.Resolve(PoolScope.Single, sector, SectorMemory.Trusted,
                candidates);
            List<PlayableLevel> pool = SectorScopePolicy.Apply(merged, scope);
            string scopeText = SectorScopePolicy.Describe(scope, candidates)
                               + (Plugin.ScopeMode == PoolScope.All ? " configured=All narrowed=Single (navigated)" : string.Empty);
            if (pool.Count == 0)
            {
                reason = "the sector the press switched to ('" + sector + "') has no playable level [" + detail + "] "
                         + scopeText + " (scope=" + Plugin.ScopeMode + ")";
                return SectorAction.Abandon;
            }

            // A ring the page itself draws is backed by the game even before its block is in the catalog.
            SectorMemory.Trust(sector, "the cold-start press switched the page onto it", true);
            var ids = new List<string>(pool.Count);
            for (int i = 0; i < pool.Count; i++) ids.Add(pool[i].Id);
            string picked = Bag.Next(ids, History.Entries, Plugin.AvoidRecent.Value, avoidRepeats: true);
            PlayableLevel target = pool.Find(candidate => candidate.Id == picked);
            if (target == null)
            {
                reason = "the bag handed out an id that is not in the cold-start pool: " + picked;
                return SectorAction.Abandon;
            }

            pending.Target = target;
            pending.TargetSector = LevelSource.SectorOf(sectors, target.Id) ?? target.RundownKey;
            pending.Pool = pool.Count;
            pending.Source = detail + " " + scopeText;
            pending.ColdStart = false;
            // The navigation is done: the press now starts from the sector the page really shows, and the earlier request
            // is spent. Without this, an old RequestedSector/StartedSector could flag the real target as a hand pick.
            pending.StartedSector = sector;
            pending.LastSector = sector;
            pending.RequestedSector = null;
            Plugin.LogInfo("press step (" + pending.Point + "): cold start drew " + target.ShortLabel + " ["
                           + target.Id + "] inside sector '" + sector + "' (pool=" + pool.Count + " remaining="
                           + Bag.Remaining + ") [" + detail + "] " + scopeText);
            reason = SectorFlowPolicy.ReasonWaitingIcon;
            return SectorAction.WaitSector;   // the icon stage runs on the following ticks, in that same sector
        }

        private static string Describe(string sector, string evidence)
        {
            return (string.IsNullOrEmpty(sector) ? "<none>" : sector)
                   + (string.IsNullOrEmpty(evidence) ? string.Empty : " (" + evidence + ")");
        }

        /// <summary>Applies the pending target through the game's own handler for the current route.</summary>
        private static string ApplyNow(Pending pending, string tail)
        {
            PlayableLevel target = pending.Target;
            if (target == null)
            {
                // Cold start has not drawn a level yet: nothing may be applied and nothing may be requeued.
                return "正在准备关卡…";
            }
            ApplyOutcome outcome = LevelApplier.TryApply(target, out string applied);
            if (outcome == ApplyOutcome.Applied)
            {
                // The press is finished. Without this the pending press stayed alive, PollConfirmation re-stepped it on
                // every frame, and the same applied change was recorded (and the room step restarted) once per frame.
                _pending = null;
                // A confirmed preview is a selection, not a room: with no lobby the mod now waits (bounded) for the
                // game's own host button for exactly that level and presses it once, instead of ending every press with
                // "select it, then press create lobby" - which is the second manual step the machine log of 1.0.4 shows.
                // The page stage is not part of this decision: the confirmation frame logs no stage at all, so the old
                // map-only rule was gating on an inference from the previous step (:2603) and never started the room.
                if (LevelApplier.LastRoute == LevelApplier.RoutePreview && !InLobbyNow())
                    return StartHosting(pending.Point, target, applied, tail);

                Record(target.Id);
                Plugin.LogInfo("press applied (" + pending.Point + "): " + target.ShortLabel + " [" + target.Id + "] "
                               + applied + tail);
                return LevelApplier.LastRoute == LevelApplier.RoutePreview ? "已选择（未创建大厅）" : "已更换";
            }

            if (outcome == ApplyOutcome.Pending)
            {
                pending.Invoked = true;
                pending.Started = Now();
                _pending = pending;
                Plugin.LogInfo("press pending (" + pending.Point + "): " + target.ShortLabel + " [" + target.Id + "] "
                               + applied + tail);
                return "已发送…";
            }

            // A definitive failure for this target goes to the back of the bag. A transient failure keeps the retry.
            _pending = null;
            if (LevelApplier.LastRefusalIsFinal) Bag.RequeueDeferred(target.Id);
            else Bag.Requeue(target.Id);
            Plugin.LogInfo("press failed (" + pending.Point + "): " + target.ShortLabel + " [" + target.Id + "] "
                           + applied + Route(pending) + " (level requeued, history unchanged)" + tail);
            return "未生效，请重试";
        }

        /// <summary>
        /// Main-thread tick (every frame, from the pump). Drives the sector/icon stage, then hands the native
        /// confirmation to <see cref="LevelApplier.Poll"/>. Never invokes a handler after the budget expired.
        /// </summary>
        public static void PollConfirmation()
        {
            if (_hosting != null)
            {
                PollHosting();
                return;
            }

            Pending pending = _pending;
            if (pending == null) return;

            if (pending.Invoked)
            {
                if (!LevelApplier.Busy)
                {
                    // Already retired (or cancelled on unload): nothing left to confirm.
                    _pending = null;
                    return;
                }
                try
                {
                    ApplyOutcome outcome = LevelApplier.Poll(pending.Target.Id, out string detail);
                    if (outcome == ApplyOutcome.Pending) return;

                    _pending = null;
                    string tail = " pool=" + pending.Pool + " remaining=" + Bag.Remaining + " source=["
                                  + pending.Source + "]";
                    if (outcome == ApplyOutcome.Applied)
                    {
                        SectorMemory.Trust(pending.TargetSector, "a confirmed change landed on it",
                            LevelSource.KnowsSector(pending.TargetSector));
                        // Same rule as the immediate path: a preview that the game confirmed <b>asynchronously</b> is still
                        // only a selection, so it starts the room as well. Without this branch a polled confirmation ended
                        // with "select it, press create lobby" and the manual step came back.
                        if (LevelApplier.LastRoute == LevelApplier.RoutePreview && !InLobbyNow())
                        {
                            Flash(pending.Point, StartHosting(pending.Point, pending.Target, detail, tail));
                            return;
                        }
                        Record(pending.Target.Id);
                        Plugin.LogInfo("press applied (" + pending.Point + "): " + pending.Target.ShortLabel + " ["
                                       + pending.Target.Id + "] " + detail + tail);
                        Flash(pending.Point, LevelApplier.LastRoute == LevelApplier.RoutePreview
                            ? "已选择（未创建大厅）" : "已更换");
                        return;
                    }

                    // A change the game never confirmed is not counted and not recorded: the level goes to the back of the
                    // bag so the next press draws a different one, instead of re-drawing the same failing target.
                    if (LevelApplier.LastRefusalIsFinal) Bag.RequeueDeferred(pending.Target.Id);
                    else Bag.Requeue(pending.Target.Id);
                    Plugin.LogInfo("press failed (" + pending.Point + "): " + pending.Target.ShortLabel + " ["
                                   + pending.Target.Id + "] " + detail + " (level requeued, history untouched)" + tail);
                    Flash(pending.Point, "未生效，请重试");
                }
                catch (Exception error)
                {
                    Plugin.WarnOnce("press-confirm", error);
                }
                return;
            }

            try
            {
                SectorAction action = Step(pending, out string reason);
                string tail = " pool=" + pending.Pool + " remaining=" + Bag.Remaining + " source=["
                              + pending.Source + "]";
                switch (action)
                {
                    case SectorAction.WaitSector:
                        return;

                    case SectorAction.InvokeIcon:
                    case SectorAction.InvokeChange:
                        if (!SectorFlowPolicy.MayInvoke(action, Now() - pending.Started, SectorBudgetSeconds,
                                out string late))
                        {
                            Abandon(pending, late, tail);
                            return;
                        }
                        // A cold-start press has no level yet (Target is null): the label must not be dereferenced. The old
                        // line threw a NullReferenceException every frame while a lobby appeared during the sector step -
                        // swallowed by WarnOnce, with the button pinned on "正在切换分区…" until the budget ran out.
                        Plugin.LogInfo("press step (" + pending.Point + "): " + reason + " ["
                                       + (pending.Target == null
                                           ? pending.TargetSector ?? "<cold start>"
                                           : pending.Target.ShortLabel) + "]");
                        ApplyNow(pending, tail);
                        return;
                    default:
                        Abandon(pending, reason, tail);
                        return;
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("press-step", error);
            }
        }
        private static void Abandon(Pending pending, string reason, string tail)
        {
            _pending = null;
            if (pending.Target != null) Bag.Requeue(pending.Target.Id);
            Plugin.LogInfo("press abandoned (" + pending.Point + "): " + reason + " (game untouched"
                           + (pending.Target == null ? string.Empty : ", level requeued") + ", history untouched)" + tail);
            Flash(pending.Point, "分区未就绪");
        }

        private static void Flash(EntryPoint point, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            NativeEntry entry = Entries.Current(point);
            if (entry == null || !entry.Alive()) return;
            entry.Flash(text);
        }

        /// <summary>The route the applier reported for this attempt, if it named one (diagnostics only).</summary>
        private static string Route(Pending pending)
        {
            string why = LevelApplier.LastSwitchReason;
            return string.IsNullOrEmpty(why) ? string.Empty : " route=" + why;
        }

        /// <summary>True when there is no lobby right now (an unreadable SNet counts as "no lobby").</summary>
        private static bool InLobbyNow()
        {
            try { return SNetwork.SNet.IsInLobby; }
            catch (Exception) { return false; }
        }

        /// <summary>True when this player is the host of a lobby right now.</summary>
        private static bool InLobbyAsMasterNow()
        {
            try { return SNetwork.SNet.IsInLobby && SNetwork.SNet.IsMaster; }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// Starts the room for a level that is already selected: waits (bounded) for the game's own host button to be
        /// there for exactly that level, presses it once, then waits (bounded) for the game to report
        /// <b>this player as the host of a lobby</b>.
        ///
        /// Two things this deliberately does not do:
        ///   * it does not require a page stage. The click that opens the selection stage is logged at :2603
        ///     (<c>stage=selection</c>) and the confirmation frame itself logs no stage, so the earlier "map stage only"
        ///     test was rejecting a press on an inferred (not measured) stage - and the room step never ran;
        ///   * it does not press twice. The native host button is invoked at most once per press, and only while the
        ///     window still shows the confirmed level - a manual pick or a page change before that cancels the room
        ///     instead of starting a room for a level nobody is looking at.
        ///
        /// History follows the selection, not the room: the level the game confirmed is recorded <b>here, on entry and
        /// before any room decision</b>, so a room attempt that is cancelled, times out, is switched off, or is dropped by
        /// an unload (<see cref="CancelPending"/>) can never lose a selection that was already confirmed. Exactly once.
        /// <c>General/AutoCreateLobby = false</c> turns the room step off entirely.
        /// </summary>
        private static string StartHosting(EntryPoint point, PlayableLevel target, string applied, string tail)
        {
            // The one record of a confirmed preview that goes on to the room step. Every exit below (switch off,
            // deadline, cancel, unload) is therefore past it, and FinishHosting writes no history at all.
            Record(target.Id);

            if (!Plugin.AutoCreateLobby.Value)
            {
                Plugin.LogInfo("press applied (" + point + "): " + target.ShortLabel + " [" + target.Id + "] " + applied
                               + " (AutoCreateLobby is off: only selected, no room requested)" + tail);
                return "已选择（未创建大厅）";
            }

            var hosting = new Hosting
            {
                Target = target,
                TargetId = target.Id,
                Label = target.ShortLabel,
                Point = point,
                Applied = applied,
                Tail = tail,
                WaitDeadline = Now() + HostReadySeconds,
            };
            _hosting = hosting;
            string caption = AdvanceHosting(hosting);
            hosting.LastCaption = caption;
            return caption;
        }

        /// <summary>
        /// One step of the bounded room creation, run from the press frame and from every later frame:
        /// <list type="number">
        /// <item>already the host of a lobby - the room exists, done;</item>
        /// <item>pressed - wait for <c>SNet</c> until the lobby deadline, never pressing again;</item>
        /// <item>not pressed - ask the applier for the host button: it answers <see cref="ApplyOutcome.NotYet"/> while
        /// the window is still being filled in (the icon handler returns in the same frame), <see cref="ApplyOutcome.Pending"/>
        /// once it really invoked it, and <see cref="ApplyOutcome.Refused"/> when the level is no longer the window's
        /// selection or the button is gone.</item>
        /// </list>
        /// The wait for the button is bounded by <see cref="HostReadySeconds"/>: a window that never draws it is a
        /// real "no room", reported with the game's own reason, not a dead button.
        /// </summary>
        private static string AdvanceHosting(Hosting hosting)
        {
            // Everything that must be decided BEFORE the native host button is touched: the switch, AutoCreateLobby, the
            // page, and the window's own target. Once the button has been pressed the room belongs to this press and only
            // the room/target checks below apply.
            if (!hosting.Pressed)
            {
                if (HostingCancelled(hosting, out string cancelled))
                {
                    FinishHosting(hosting, cancelled);
                    return "已选择；未创建大厅";
                }
                if (Now() > hosting.WaitDeadline)
                {
                    // Checked before TryHost: a press that finally became pressable after the budget is not invoked.
                    FinishHosting(hosting, "the window's own host button was not pressable within "
                                           + HostReadySeconds.ToString("0") + "s, so no room was requested");
                    return "已选择；未创建大厅";
                }
            }

            if (hosting.Pressed)
            {
                // The room's identity is the Steam lobby id, captured the first time it is readable for this press - the
                // same source the cross-rundown change uses (LevelApplier reads SNet.Lobby.Identifier.ID, never the
                // expedition's sessionGUID). Without it there is no proof that this press produced a room.
                //
                // One frame is sampled once, in a fixed order (lobby flag -> host flag -> room id), and EVERY read keeps
                // its validity: a read that throws is UNKNOWN, not false. rev6 went through two helpers that swallowed
                // the exception and returned false, so a single bad frame after the latch looked like a room that had
                // been left or lost; and the native button publishes the id one frame before SNet propagates IsMaster
                // (1.0.4 Survival, three presses), which rev6 read as "the host role was lost".
                bool inLobbyKnown = true;
                bool inLobby = false;
                try
                {
                    inLobby = SNetwork.SNet.IsInLobby;
                }
                catch (Exception error)
                {
                    inLobbyKnown = false;
                    Plugin.WarnOnce("host-inlobby", error);
                }

                bool masterKnown = inLobbyKnown;
                bool master = false;
                if (inLobbyKnown)
                {
                    try
                    {
                        master = inLobby && SNetwork.SNet.IsMaster;
                    }
                    catch (Exception error)
                    {
                        masterKnown = false;
                        Plugin.WarnOnce("host-ismaster", error);
                    }
                }

                bool roomNowKnown = false;
                ulong roomNow = 0;
                string roomWhy = "the lobby flag could not be read";
                if (inLobbyKnown) roomNowKnown = LevelApplier.TryReadRoomId(inLobby, out roomNow, out roomWhy);
                if (roomNowKnown && roomNow != 0 && hosting.RoomId == 0)
                {
                    hosting.RoomId = roomNow;
                    Plugin.LogInfo("press hosting (" + hosting.Point + "): room identity " + roomNow + " (" + roomWhy + ")"
                                   + hosting.Tail);
                }
                // The host role is latched against THIS room, and only from readings that all answered this frame. Only a
                // room this player was really seen hosting can later be left or lost (HostPolicy), so the first
                // join/master propagation waits instead of cancelling.
                if (!hosting.HostConfirmed && inLobbyKnown && masterKnown && inLobby && master &&
                    roomNowKnown && hosting.RoomId != 0 && roomNow == hosting.RoomId)
                {
                    hosting.HostConfirmed = true;
                    Plugin.LogInfo("press hosting (" + hosting.Point + "): this player is the lobby host of room "
                                   + hosting.RoomId + " (this frame read the lobby flag, isMaster and the room id)"
                                   + hosting.Tail);
                }
                bool targetActive = LevelApplier.ActiveTargetConfirmed(hosting.Target, out string active);
                // The native host path finishes by switching to the loadout page (CM_Utils coroutine @0x1817a695b), so the
                // page is waited for, never forced: "complete success" means room + level + the machine's own page step.
                bool loadout = LevelApplier.LoadoutShown(out string page);
                var facts = new HostFacts(pressed: true, inLobby: inLobby, master: master,
                    targetActive: targetActive, loadoutShown: loadout, roomId: hosting.RoomId, roomIdNow: roomNow,
                    withinDeadline: Now() <= hosting.LobbyDeadline, hostConfirmed: hosting.HostConfirmed,
                    hostStateKnown: inLobbyKnown && masterKnown, roomIdNowKnown: roomNowKnown);
                HostVerdict verdict = HostPolicy.Decide(facts, out string reason);
                string room = hosting.RoomId != 0 ? hosting.RoomId.ToString() : "<no room id>";
                string roomState = "inLobby=" + (inLobbyKnown ? (inLobby ? "True" : "False") : "unread")
                                   + ", isMaster=" + (masterKnown ? (master ? "True" : "False") : "unread")
                                   + ", roomIdNow=" + (roomNowKnown ? (roomNow != 0 ? roomNow.ToString() : "none") : "unread")
                                   + ", hostConfirmed=" + (hosting.HostConfirmed ? "True" : "False");
                switch (verdict)
                {
                    case HostVerdict.Created:
                        FinishHosting(hosting, "the game reports this player as the lobby host of room " + room
                                               + " and is on the loadout page ("
                                               + active + "; " + page + "; " + roomState + ")");
                        return "已创建大厅";
                    case HostVerdict.RoomGone:
                        FinishHosting(hosting, "the room this press produced (" + room + ") is gone: " + reason
                                               + " (" + roomWhy + "; " + roomState + "); no room is claimed");
                        return "已选择；未创建大厅";
                    case HostVerdict.NotHost:
                        FinishHosting(hosting, "no room of this press: " + reason
                                               + " (room " + room + "; " + roomWhy + "; " + roomState + ")");
                        return "已选择；未创建大厅";
                    case HostVerdict.WaitForRoom:
                        return "正在创建大厅…";
                    default:
                        FinishHosting(hosting, HostTimeout(verdict, reason, room, roomWhy, active, page, roomState));
                        if (verdict == HostVerdict.LateLoadoutMissing) return "已建房；未进装备页";
                        if (verdict == HostVerdict.LateAfterDeadline) return "已建房（超时确认）";
                        // "未创建大厅" is a claim of ABSENCE, and these two verdicts do not support it: the last frame
                        // simply could not read the lobby/host state, or a room id was seen earlier and is unreadable now
                        // (with HostConfirmed possibly already latched - a room really may exist). The caption therefore
                        // says only that creation is unconfirmed, never that no room exists.
                        if (verdict == HostVerdict.LateNoRoomId || verdict == HostVerdict.LateUnreadable)
                            return "已选择；未确认建房";
                        return "已选择；未创建大厅";
                }
            }

            // Nothing has been pressed yet: a room that already exists was created by the player, so it is not this
            // press's room and must not be claimed as one. "No room" is therefore a precondition, not an assumption:
            // the lobby flag must be false AND no room identity may be readable.
            ulong existing = LevelApplier.RoomId(out string existingWhy);
            if (InLobbyNow() || existing != 0)
            {
                FinishHosting(hosting, "a room already existed before this press requested one ("
                                       + (existing != 0 ? "room " + existing : "the lobby flag is on")
                                       + "; " + existingWhy + "): the room is the player's own, not this press's");
                return "已选择；未创建大厅";
            }

            ApplyOutcome host = LevelApplier.TryHost(hosting.Target, out string hostDetail);
            if (host == ApplyOutcome.Pending)
            {
                hosting.Pressed = true;
                hosting.LobbyDeadline = Now() + LobbyNewDeadlineSeconds;
                Plugin.LogInfo("press hosting (" + hosting.Point + "): " + hosting.Label + " [" + hosting.TargetId + "] "
                               + hosting.Applied + "; " + hostDetail + " (up to "
                               + LobbyNewDeadlineSeconds.ToString("0") + "s)" + hosting.Tail);
                return "正在创建大厅…";
            }

            bool retryable = host == ApplyOutcome.NotYet ||
                             (host == ApplyOutcome.Refused && !LevelApplier.LastRefusalIsFinal);
            if (retryable)
            {
                if (Now() <= hosting.WaitDeadline) return "正在创建大厅…";
                FinishHosting(hosting, "the window never made its own host button pressable for this level (" + hostDetail + ")");
                return "已选择；未创建大厅";
            }

            FinishHosting(hosting, "no room started: " + hostDetail);
            return "已选择；未创建大厅";
        }

        /// <summary>
        /// True when the room step must not even try the native host button any more: the entry was switched off, the
        /// config turned AutoCreateLobby off, the rundown page/window is gone, or the window shows another level. The
        /// confirmation of the level itself is kept (history is still written once by <see cref="FinishHosting"/>) -
        /// only the room is abandoned, because it would no longer be the room this press asked for.
        /// </summary>
        private static bool HostingCancelled(Hosting hosting, out string detail)
        {
            detail = string.Empty;
            if (!Plugin.Switches.Wants(hosting.Point))
            {
                detail = "the entry was switched off in the config before a room was requested";
                return true;
            }
            if (!Plugin.AutoCreateLobby.Value)
            {
                detail = "AutoCreateLobby was turned off before a room was requested";
                return true;
            }

            // Has the player really left the rundown screen? Only the menu's own page field naming another page proves
            // a leave; the scene rebuilds the layer and the page object, so "nothing readable" is given a bounded grace
            // (PageGraceSeconds) instead of being taken as a verdict. This is a page-presence question, not the old
            // stage gate: the press itself opens the selection stage (LogOutput.log:2603), and requiring "map" here is
            // what kept 1.0.4 from creating the room.
            PageSighting sighting = LevelApplier.RundownPage(out string pageDetail);
            CM_ExpeditionWindow window = sighting == PageSighting.Here ? LevelApplier.Window() : null;
            if (sighting == PageSighting.Here && window == null) sighting = PageSighting.Unreadable;

            if (PageGracePolicy.Gone(sighting, hosting.PageUnknownSince, Now(), PageGraceSeconds, out string gone))
            {
                detail = gone + " (" + pageDetail + "): no room is started";
                return true;
            }
            if (sighting == PageSighting.Unreadable)
            {
                if (hosting.PageUnknownSince <= 0f) hosting.PageUnknownSince = Now();
                return false;
            }
            hosting.PageUnknownSince = 0f;

            if (!LevelApplier.WindowShowsTarget(window, hosting.Target, out string shown, out bool readable) && readable)
            {
                detail = "the window shows another level now (" + shown + "), so no room is started";
                return true;
            }
            return false;
        }

        /// <summary>
        /// The late failures, each as its own sentence: no readable room identity at all (or one that could not be read
        /// again), a lobby/host state that never answered, a room that was readable but whose host flag never arrived,
        /// everything confirmed only after the budget, a room running another level, and the room + level confirmed with
        /// the native loadout page missing. "The room and this level were confirmed" is never said about a room whose
        /// level is not confirmed, and an unanswered read is never written as a leave or as a missing page.
        /// </summary>
        private static string HostTimeout(HostVerdict verdict, string reason, string room, string roomWhy,
            string active, string page, string host)
        {
            string budget = LobbyNewDeadlineSeconds.ToString("0");
            switch (verdict)
            {
                case HostVerdict.LateNoRoomId:
                    // The reason distinguishes "never readable" from "seen earlier, not readable again": both end here,
                    // neither claims a room.
                    return reason + " within " + budget + "s of the single host-button press ("
                           + roomWhy + "; " + host + "); no room is claimed";
                case HostVerdict.LateUnreadable:
                    // The read itself did not answer: not a leave, not a room, nothing claimed.
                    return "the lobby/host state could not be read within " + budget
                           + "s of the single host-button press (" + roomWhy + "; " + host
                           + "); no room is claimed and no leave is reported";
                case HostVerdict.LateNeverHosted:
                    // The room identity arrived but the host flag never did: this press cannot claim that room, and the
                    // sentence says exactly that instead of pretending the room was lost (the rev6 defect).
                    return "room " + room + " was readable, but this player was never reported as its host within "
                           + budget + "s of the single host-button press (" + roomWhy + "; " + host + ")";
                case HostVerdict.LateAfterDeadline:
                    // "were first read together on a frame after the budget", not "happened after it": the three facts may
                    // well have landed earlier and only been readable on this frame.
                    return "room " + room + ", this level and the native loadout page were first read together on a frame "
                           + "after the " + budget + "s budget (" + host + "; " + active + "; " + page + ")";
                case HostVerdict.LateTargetMismatch:
                    return "room " + room + " exists, but its active expedition is not this level within " + budget
                           + "s (" + active + "; " + host + ")";
                default:
                    return "room " + room + " and this level were confirmed, but the native loadout page was not reached"
                           + " within " + budget + "s (" + active + "; " + page + "; " + host + ")";
            }
        }


        /// <summary>
        /// Ends a room attempt. History is <b>not</b> written here: the selection was already recorded when
        /// <see cref="StartHosting"/> was entered, which is the only place that can also cover a room attempt dropped by
        /// an unload. The log says which outcome happened, so a support log answers "did the mod create the room"
        /// without guessing.
        /// </summary>
        private static void FinishHosting(Hosting hosting, string detail)
        {
            _hosting = null;
            Plugin.LogInfo("press hosted (" + hosting.Point + "): " + hosting.Label + " [" + hosting.TargetId + "] "
                           + detail + "; the level stays selected and the selection was already recorded");
        }

        /// <summary>
        /// Bounded wait for the room the host button was supposed to start. "Created" means this player is the
        /// <b>host</b> of a lobby: joining somebody else's room is not the room this press asked for and is reported as
        /// "not created".
        /// </summary>
        private static void PollHosting()
        {
            Hosting hosting = _hosting;
            if (hosting == null) return;
            string caption = AdvanceHosting(hosting);
            if (string.IsNullOrEmpty(caption) || string.Equals(caption, hosting.LastCaption, StringComparison.Ordinal))
                return;
            hosting.LastCaption = caption;
            Flash(hosting.Point, caption);
        }

        private static float Now()
        {
            try { return UnityEngine.Time.unscaledTime; }
            catch (Exception) { return Environment.TickCount / 1000f; }
        }

        /// <summary>
        /// Plugin unload: forget the in-flight press and drop any room attempt. The history is left as it is - a preview
        /// the game had already confirmed was recorded when <see cref="StartHosting"/> was entered, so dropping the room
        /// still never loses the selection.
        /// </summary>
        public static void CancelPending()
        {
            _pending = null;
            _hosting = null;
            LevelApplier.Cancel();
        }

        /// <summary>
        /// The only writer of history: called for a change the game reported (the direct apply and the polled apply) and
        /// once on entry to <see cref="StartHosting"/> for a confirmed preview that goes on to the room step.
        /// </summary>
        private static void Record(string id)
        {
            LevelHistory history = History;
            history.Record(id);
            Plugin.SaveHistory(history);
        }

        private static LevelHistory LoadHistory()
        {
            int capacity = 32;
            try { capacity = Math.Max(1, Plugin.HistoryCapacity.Value); }
            catch (Exception) { }
            try
            {
                if (Plugin.PersistHistory.Value && System.IO.File.Exists(Plugin.HistoryPath))
                {
                    return LevelHistory.FromText(System.IO.File.ReadAllText(Plugin.HistoryPath), capacity);
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("history-load", error);
            }
            return new LevelHistory(capacity);
        }

        /// <summary>
        /// Config hot reload: re-apply the history knobs while the game is running. A press that is still in its
        /// sector stage is cancelled, because the scope/label it was drawn under may just have changed - it writes no
        /// history and the level goes back to the head of the bag.
        /// </summary>
        public static void OnConfigReloaded()
        {
            try
            {
                Pending pending = _pending;
                if (pending != null && !pending.Invoked)
                {
                    _pending = null;
                    // A cold-start press has no level yet (Target is null): there is nothing to put back in the bag, but
                    // the press is still cancelled and the button must say so. The old code touched Target.Id here, threw,
                    // and the swallowed exception left the caption on "正在切换分区…" with the press silently dropped.
                    if (pending.Target != null) Bag.Requeue(pending.Target.Id);
                    Plugin.LogInfo("press cancelled (" + pending.Point + "): the config changed while the press was waiting"
                                   + (pending.Target == null
                                       ? " (cold start: no level drawn yet, nothing to requeue)"
                                       : " (level requeued)")
                                   + "; nothing was invoked for it");
                    Flash(pending.Point, "已取消");
                }
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("press-reload", error);
            }

            try
            {
                LevelHistory history = History;
                int capacity = Math.Max(1, Plugin.HistoryCapacity.Value);
                history.SetCapacity(capacity);
                if (!Plugin.PersistHistory.Value)
                {
                    Plugin.LogInfo("history persistence is off; " + Plugin.HistoryPath + " is not written");
                    return;
                }
                Plugin.LogInfo("history capacity=" + capacity + " persist=true entries=" + history.Count);
            }
            catch (Exception error)
            {
                Plugin.WarnOnce("history-reload", error);
            }
        }
    }
}
