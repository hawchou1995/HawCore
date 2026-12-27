using System;
using System.Collections.Generic;
using Gear;
using HawChow.EquipmentTimers.Audio;
using HawChow.EquipmentTimers.Diagnostics;
using HawChow.EquipmentTimers.Game;
using HawChow.EquipmentTimers.Timers;
using GameData;
using Player;
using SNetwork;
using TMPro;
using UnityEngine;

namespace HawChow.EquipmentTimers.Ui;

// All HUD state and all logic live here, as plain managed state on a plain managed type.
//
// Why it is not on the injected MonoBehaviour: BepInEx/ClassInjector turns the MonoBehaviour into a
// real IL2CPP class whose instance layout is built from the eligible fields only, while managed
// collections and managed helper types are not eligible. Keeping list/dictionary/log state on such
// an object is exactly the kind of layout mismatch that surfaces as a delayed coreclr access
// violation (the same reason the workspace's SDTHostFix keeps its injected runner field-free).
// The injected component is now an empty pump; everything it needs is static here.
internal static class TimerController
{
    private const float ProbeSeconds = 0.5f;

    // The native HUD can show at most these four gear rows; each one owns its own label.
    private static readonly InventorySlot[] Slots =
    {
        InventorySlot.GearStandard,
        InventorySlot.GearSpecial,
        InventorySlot.GearClass,
        InventorySlot.GearMelee
    };

    private static readonly List<TimerSlotRow> Rows = new List<TimerSlotRow>(Slots.Length);
    private static readonly Dictionary<InventorySlot, ItemEquippable> Items = new Dictionary<InventorySlot, ItemEquippable>();

    private static BoundedLog _log;
    private static PlayerAgent _localPlayer;
    private static PlayerAgent _player;

    // The locally owned agent, for features that live outside the HUD pump (the alarm-door call). Callers must
    // not cache it: level cleanup clears the handle and a destroyed wrapper has to read as null.
    internal static PlayerAgent LocalPlayer
    {
        get { return TimerSlotRow.IsAlive(_localPlayer) ? _localPlayer : null; }
    }
    private static PlayerInventoryBase _inventory;
    private static PUI_Inventory _hud;
    private static float _nextHudProbe;
    private static float _nextInventoryProbe;
    private static float _nextSlotScan;
    private static bool _slotsDirty = true;
    private static bool _initialised;
    private static int _budget;
    private static readonly RepeatGate ResetLogGate = new RepeatGate();

    // One warn line per slot for a failing native read, and a permanent note of which lookup works.
    private static readonly SlotReadDiagnostics SlotDiagnostics = new SlotReadDiagnostics(Slots.Length);
    private static bool _slotReadFellBack;

    // The label-creation budget of the current Unity frame (see RowAdmission), plus the frame index it
    // belongs to. Only a real TextMeshPro creation consumes it.
    private static RowAdmission _admission;
    private static int _admissionFrame = int.MinValue;
    private static int _createdLabelLogs;


    internal static void Initialize()
    {
        if (_initialised)
            return;
        _initialised = true;
        TimerPerfDiagnostics.Reset();
        _budget = Plugin.LogLineBudget;
        _log = new BoundedLog(
            message => Plugin.Instance?.Log.LogInfo(message),
            message => Plugin.Instance?.Log.LogWarning(message),
            _budget);
        _slotsDirty = true;
        _nextHudProbe = 0f;
        _nextInventoryProbe = 0f;
        _nextSlotScan = 0f;
        SlotDiagnostics.Reset();
        _slotReadFellBack = false;
        System.Array.Clear(ItemProbeWarned, 0, ItemProbeWarned.Length);
        _admissionFrame = int.MinValue;
        _admission = default;
        _createdLabelLogs = 0;
        _log.Info("[hud] controller initialised; budget=" + _budget + " lines.");
    }


    internal static void Shutdown()
    {
        Items.Clear();
        _hud = null;
        _inventory = null;
        _player = null;
        _localPlayer = null;
        _slotsDirty = true;
        _initialised = false;
        TimerPerfDiagnostics.Reset();
        ResetLogGate.Reset();
        System.Array.Clear(ItemProbeWarned, 0, ItemProbeWarned.Length);
        _log = null;
    }

    // ------------------------------------------------------------------ patch entry points

    internal static void AttachLocalPlayer(PlayerAgent player)
    {
        _localPlayer = player;
        _player = null;
        _inventory = null;
        _nextInventoryProbe = 0f;
        if (!_initialised)
            return;
        BindPlayer();
    }

    // Called from the postfix of a native method that the menu invokes thousands of times per second
    // (measured 3,500/s). The instance handed in here is frequently ALREADY DESTROYED (the menu rebuilds
    // the HUD continuously and `__instance != null` came back False in the probe runs), so this method
    // must not adopt it, compare pointers with it, or dereference it in any way. It is only an
    // invalidation hint; EnsureHud re-acquires the layer from GuiManager on its own throttle, where
    // every native read is guarded.
    internal static void NotifyHudRebuilt(PUI_Inventory hud)
    {
        if (hud == null)
            return;
        _slotsDirty = true;
    }

    // Level teardown: every cached native handle belongs to the level that is going away.
    internal static void NotifyLevelCleanup()
    {
        // The alarm-door call keeps only two clock readings. Clearing them on every level cleanup - even before
        // the HUD is initialised - means nothing from the previous level can suppress a call in the next one.
        AlarmDoorCall.Reset();

        if (!_initialised)
            return;

        _hud = null;
        _inventory = null;
        _player = null;
        _nextHudProbe = 0f;
        _nextInventoryProbe = 0f;
        _slotsDirty = true;


        if (!TimerSlotRow.IsAlive(_localPlayer))
            _localPlayer = null;
    }

    // ------------------------------------------------------------------ frame pump

    internal static void Tick(float now)
    {
        bool timed = false;
        try
        {
            if (!_initialised)
                Initialize();
            if (!Plugin.Ready)
                return;
            timed = TimerPerfDiagnostics.Begin(Plugin.PerformanceTiming != null && Plugin.PerformanceTiming.Value);

            int budget = Plugin.LogLineBudget;
            if (budget != _budget)
            {
                _budget = budget;
                _log.SetBudget(budget);
            }


            if (!Plugin.Enabled.Value)
            {
                ResetScannerTrackers();
                HideRows();
                return;
            }

            long phase = TimerPerfDiagnostics.Stamp();
            bool hudReady = EnsureHud(now);
            TimerPerfDiagnostics.Mark(TimerPerfPhase.Hud, phase);
            if (!hudReady)
            {
                AdvanceScannerRowsWithoutAnchor(now, Plugin.Policy);
                HideRows();
                return;
            }

            phase = TimerPerfDiagnostics.Stamp();
            bool inventoryReady = EnsureInventory(now);
            TimerPerfDiagnostics.Mark(TimerPerfPhase.Inventory, phase);
            if (!inventoryReady)
            {
                AdvanceScannerRowsWithoutAnchor(now, Plugin.Policy);
                HideRows();
                return;
            }

            phase = TimerPerfDiagnostics.Stamp();
            ScanSlots(now);
            TimerPerfDiagnostics.Mark(TimerPerfPhase.Scan, phase);
            phase = TimerPerfDiagnostics.Stamp();
            SyncSlotItems();
            TimerPerfDiagnostics.Mark(TimerPerfPhase.Items, phase);
            phase = TimerPerfDiagnostics.Stamp();
            UpdateRows(now);
            TimerPerfDiagnostics.Mark(TimerPerfPhase.Rows, phase);
        }
        catch (Exception error)
        {
            if (_log != null && _log.HasWarnBudget)
                _log.Warn("[hud] update failed: " + error.GetType().Name + ": " + error.Message);
            ResetScannerTrackers();
            HideRows();
        }
        finally
        {
            if (timed) TimerPerfDiagnostics.End();
        }
    }


    private static void BindPlayer()
    {
        PlayerAgent player = _localPlayer;
        if (!TimerSlotRow.IsAlive(player))
        {
            _localPlayer = null;
            return;
        }

        if (_player != null && _player.Pointer == player.Pointer && _inventory != null)
            return;

        _player = player;
        _inventory = SafeInventory(player);
        _slotsDirty = true;
        if (_log.HasInfoBudget)
            _log.Info("[hud] local player bound; inventory=" + (_inventory != null ? "ready" : "pending") + ".");
    }

    private static bool EnsureHud(float now)
    {
        // Trust the cached handle; any native read that fails surfaces in ScanSlots, which drops it.
        // Revalidating with a native `gameObject` call here is exactly the sort of dereference that
        // must not happen on a wrapper the per-frame postfix may have handed us.
        if (_hud != null)
            return true;

        HideRows();
        if (now < _nextHudProbe)
            return false;
        _nextHudProbe = now + ProbeSeconds;

        PUI_Inventory acquired;
        try
        {
            PlayerGuiLayer layer = GuiManager.PlayerLayer;
            if (layer == null)
                return false;
            acquired = layer.Inventory;
        }
        catch (Exception error)
        {
            _hud = null;
            if (_log.HasWarnBudget)
                _log.Warn("[hud] player layer unavailable: " + error.GetType().Name);
            return false;
        }

        if (acquired == null)
            return false;

        _hud = acquired;
        _slotsDirty = true;
        if (_log.HasInfoBudget)
            _log.Info("[hud] player inventory HUD acquired.");
        return true;
    }

    private static bool EnsureInventory(float now)
    {
        if (_inventory != null)
            return true;

        _player = null;
        if (now < _nextInventoryProbe)
            return false;
        _nextInventoryProbe = now + ProbeSeconds;

        PlayerInventoryBase inventory;
        try
        {
            PlayerAgent player = _localPlayer;
            if (!TimerSlotRow.IsAlive(player))
            {
                _localPlayer = null;
                return false;
            }

            _player = player;
            inventory = SafeInventory(player);
        }
        catch (Exception error)
        {
            _player = null;
            _inventory = null;
            if (_log.HasWarnBudget)
                _log.Warn("[hud] local inventory unavailable: " + error.GetType().Name);
            return false;
        }

        if (inventory == null)
        {
            _player = null;
            return false;
        }

        _inventory = inventory;
        _slotsDirty = true;
        return true;
    }

    private static PlayerInventoryBase SafeInventory(PlayerAgent player)
    {
        try
        {
            return player == null ? null : player.Inventory;
        }
        catch
        {
            return null;
        }
    }

    // Four TryGetValue lookups against the HUD dictionary; no scene traversal, no allocation.
    private static void ScanSlots(float now)
    {
        if (!_slotsDirty && now < _nextSlotScan && RowsBound())
            return;
        _nextSlotScan = now + ProbeSeconds;
        _slotsDirty = false;

        Il2CppSystem.Collections.Generic.Dictionary<InventorySlot, PUI_InventoryItem> slots;
        try
        {
            slots = _hud.m_inventorySlots;
        }
        catch (Exception error)
        {
            // The cached HUD handle is unusable: drop it so the throttled probe re-acquires it.
            _hud = null;
            DestroyRows();
            if (_log.HasWarnBudget)
                _log.Warn("[hud] slot table unavailable: " + error.GetType().Name);
            return;
        }

        if (slots == null)
        {
            DestroyRows();
            return;
        }

        for (int i = 0; i < Slots.Length; i++)
        {
            InventorySlot slot = Slots[i];
            try
            {
                PUI_InventoryItem ui;
                if (!TryResolveSlot(slots, slot, i, out ui))
                {
                    RemoveRow(slot);
                    continue;
                }

                if (ui == null || ui.CurrentState == ePUI_InventortyItemState.Empty)
                {
                    // The contract only ever draws next to a name the native HUD is actually showing.
                    RemoveRow(slot);
                    continue;
                }


                TimerSlotRow row = FindRow(slot);
                if (row == null)
                {
                    row = new TimerSlotRow(slot);
                    Rows.Add(row);
                    if (_log.HasInfoBudget)
                        _log.Info("[hud] row added for slot " + slot + " (frame " + UnityEngine.Time.frameCount + ").");
                }
                else if (row.UiItem != null && row.UiItem.Pointer != ui.Pointer)
                {
                    // Equipment switch: the native slot object was replaced. Keep the label (destroying it
                    // here is what made the whole HUD flicker) and only drop the item binding, so the new
                    // item is bound in the same frame by SyncSlotItems.
                    row.RebindUiItem(ui);
                    Items.Remove(slot);
                    continue;
                }


                row.UiItem = ui;
            }
            catch (Exception error)
            {
                RemoveRow(slot);
                if (_log.HasWarnBudget)
                    _log.Warn("[hud] slot " + slot + " unavailable: " + error.GetType().Name + ": " + error.Message);
            }
        }
    }

    // Resolves one native slot item without depending on a generic by-ref invoke.
    //
    // ContainsKey + the indexer is the idiom TheArchive 0.0.838 (loaded in this same profile) uses
    // against this very field, and neither member needs a `out` parameter. TryGetValue stays as a
    // guarded fallback, because the 2026-10-25 11:48 session proved a native MissingMethodException
    // inside this statement: whichever member refuses is named once per slot together with the
    // il2cpp message, and the surviving lookup is then used for the rest of the session.
    private static bool TryResolveSlot(
        Il2CppSystem.Collections.Generic.Dictionary<InventorySlot, PUI_InventoryItem> slots,
        InventorySlot slot,
        int slotIndex,
        out PUI_InventoryItem item)
    {
        item = null;

        if (!_slotReadFellBack)
        {
            try
            {
                if (!slots.ContainsKey(slot))
                    return true; // definitely absent: no row, no exception
                item = slots[slot];
                return true;
            }
            catch (Exception error)
            {
                _slotReadFellBack = true;
                ReportSlotFailure(slotIndex, slot, "ContainsKey/indexer", error);
            }
        }

        try
        {
            PUI_InventoryItem value;
            bool found = slots.TryGetValue(slot, out value);
            item = found ? value : null;
            return true;
        }
        catch (Exception error)
        {
            ReportSlotFailure(slotIndex, slot, "TryGetValue", error);
            return false;
        }
    }

    // Exactly one warn line per slot, ever: this runs from the frame pump.
    private static void ReportSlotFailure(int slotIndex, InventorySlot slot, string member, Exception error)
    {
        if (_log == null || !_log.HasWarnBudget)
            return;
        if (!SlotDiagnostics.ShouldReport(slotIndex))
            return;
        _log.Warn(SlotReadDiagnostics.Describe(slot.ToString(), member, error));
    }

    private static bool RowsBound()
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            if (Rows[i].UiItem == null)
                return false;
        }
        return true;
    }

    // One-shot warnings per gear slot for a failing backpack read, so a broken native lookup cannot fill
    // the bounded log from the frame pump.
    private static readonly bool[] ItemProbeWarned = new bool[TimerLayout.MaxColumnSlots];

    // Raw per-slot facts gathered inside one try/catch. The decision itself is pure (SlotItemRules) and is
    // covered by the head-less tests.
    private struct SlotProbe
    {
        public bool TryGetSucceeded;
        public bool BackpackLoaded;
        public bool InstanceAlive;
        public bool InstanceIsGear;
        public bool SlotMatches;
        public ItemEquippable Item;
    }

    // Every row asks the backpack for ITS OWN slot - the only per-slot item lookup the interop exposes:
    //   PlayerBackpackManager.TryGetItem(SNet_Player, InventorySlot, out BackpackItem)
    //   -> BackpackItem.IsLoaded, BackpackItem.Instance : Item
    //   -> Instance.TryCast<ItemEquippable>(), and Item.ItemDataBlock.inventorySlot == row.Slot as the
    //      identity proof against binding another slot's item.
    // The melee row additionally keeps the verified FirstPersonItemHolder.m_meleeWeapon fallback for the
    // case where the backpack instance is missing or is not a gear item. A row that cannot prove its item
    // is detached and draws no label: no READY/RELOAD is ever invented.
    private static void SyncSlotItems()
    {
        SNet_Player owner = null;
        try
        {
            PlayerAgent player = _player;
            if (TimerSlotRow.IsAlive(player))
                owner = player.Owner;
        }
        catch (Exception error)
        {
            owner = null;
            WarnItemProbe(0, "owner", error);
        }

        ItemEquippable holderMelee = null;
        try
        {
            PlayerAgent player = _player;
            if (TimerSlotRow.IsAlive(player) && player.FPItemHolder != null)
                holderMelee = player.FPItemHolder.m_meleeWeapon;
        }
        catch (Exception error)
        {
            holderMelee = null;
            WarnItemProbe(TimerLayout.MaxColumnSlots - 1, "holder", error);
        }
        if (!TimerSlotRow.IsAlive(holderMelee))
            holderMelee = null;


        // One shared timestamp for the whole pass: the grace clock of every row uses the same "now".
        float now = UnityEngine.Time.time;
        for (int i = 0; i < Rows.Count; i++)
        {
            TimerSlotRow row = Rows[i];
            try
            {
                SlotProbe probe = ProbeSlot(row.Slot, owner, i);
                SlotItemVerdict verdict = SlotItemRules.Decide(
                    row.Slot == InventorySlot.GearMelee,
                    owner != null,
                    probe.TryGetSucceeded,
                    probe.BackpackLoaded,
                    probe.InstanceAlive,
                    probe.InstanceIsGear,
                    probe.SlotMatches,
                    holderMelee != null);

                ItemEquippable item = verdict == SlotItemVerdict.BindBackpack
                    ? probe.Item
                    : (verdict == SlotItemVerdict.BindHolderMelee ? holderMelee : null);

                if (!TimerSlotRow.IsAlive(item))
                {
                    // A single frame around an equipment switch can miss the backpack entry. Keep the
                    // previous binding for the bounded grace window (never longer), then detach: stale
                    // text must not survive, and the row must not blink for one frame either.
                    if (row.HoldThroughItemLoss(now))
                        continue;
                    DetachItem(row);
                    continue;
                }
                row.NoteItemPresent();
                BindItem(row, item);
            }
            catch (Exception error)
            {
                DetachItem(row);
                WarnItemProbe(i, "slot " + row.Slot, error);
            }
        }
    }

    // Native per-slot item lookup with every getter guarded. Any refusal or exception leaves the facts
    // false, which makes SlotItemRules detach the row instead of binding a half-read item.
    private static SlotProbe ProbeSlot(InventorySlot slot, SNet_Player owner, int rowIndex)
    {
        var probe = new SlotProbe();
        if (owner == null)
            return probe;

        try
        {
            if (!PlayerBackpackManager.TryGetItem(owner, slot, out BackpackItem backpack) || backpack == null)
                return probe;
            probe.TryGetSucceeded = true;

            if (!backpack.IsLoaded)
                return probe;
            probe.BackpackLoaded = true;

            Item instance = backpack.Instance;
            if (instance == null || instance.Pointer == IntPtr.Zero || !TimerSlotRow.IsAlive(instance))
                return probe;
            probe.InstanceAlive = true;

            ItemEquippable gear = instance.TryCast<ItemEquippable>();
            if (gear == null)
                return probe;
            probe.InstanceIsGear = true;

            ItemDataBlock block = gear.ItemDataBlock;
            if (block == null || block.inventorySlot != slot)
                return probe;
            probe.SlotMatches = true;
            probe.Item = gear;
        }
        catch (Exception error)
        {
            probe.Item = null;
            WarnItemProbe(rowIndex, "backpack " + slot, error);
        }
        return probe;
    }

    // At most one warning per gear slot for the whole session.
    private static void WarnItemProbe(int rowIndex, string what, Exception error)
    {
        if (_log == null || !_log.HasWarnBudget)
            return;
        if (rowIndex >= 0 && rowIndex < ItemProbeWarned.Length)
        {
            if (ItemProbeWarned[rowIndex])
                return;
            ItemProbeWarned[rowIndex] = true;
        }
        _log.Warn("[hud] item probe failed (" + what + "): " + error.GetType().Name);
    }

    private static void DetachItem(TimerSlotRow row)
    {
        if (row.Item == null && row.Kind == TimerKind.None && row.Tracker == null)
            return;
        row.DetachItem();
        Items.Remove(row.Slot);
    }

    private static void BindItem(TimerSlotRow row, ItemEquippable item)
    {
        TimerKind kind;
        try
        {
            kind = GearSampler.KindOf(item);
        }
        catch (Exception error)
        {
            kind = TimerKind.None;
            if (_log.HasWarnBudget)
                _log.Warn("[hud] slot " + row.Slot + " type probe failed: " + error.GetType().Name);
        }

        bool tracked = TimerKindRules.HasTracker(kind);
        if (row.Item != null && row.Item.Pointer == item.Pointer && row.Kind == kind && (!tracked || row.Tracker != null))
            return;

        row.Item = item;
        row.ReloadLogKey = int.MinValue;
        row.ReloadLogCount = 0;
        Items[row.Slot] = item;
        if (row.Kind != kind || (tracked && row.Tracker == null))
        {
            row.Kind = kind;
            row.Tracker = tracked ? new TimerTracker(kind, Plugin.Policy) : null;
            row.Clock = kind == TimerKind.Reload ? new ReloadClock() : null;
        }
        else
        {
            row.ResetTimer();
        }

        if (_log.HasInfoBudget)
            _log.Info("[hud] slot " + row.Slot + " bound; kind=" + kind + ".");
    }

    // Reused every frame: per-row votes for the shared column (name edge / painted width / gap, all in
    // world units) plus the "this row is alive this frame" flags. No per-frame allocation, and every
    // array is bounded by the four HUD slots.
    private static readonly float[] ColumnEdges = new float[TimerLayout.MaxColumnSlots];
    private static readonly float[] ColumnWidths = new float[TimerLayout.MaxColumnSlots];
    private static readonly float[] ColumnGaps = new float[TimerLayout.MaxColumnSlots];
    private static readonly bool[] RowReady = new bool[TimerLayout.MaxColumnSlots];

    private static void UpdateRows(float now)
    {
        TimerStyle style = Plugin.Style;
        TimerPolicy policy = Plugin.Policy;

        // The label-creation budget belongs to ONE Unity frame, and UpdateRows is the only path that can
        // reach CreateLabel (Tick -> UpdateRows -> PrepareRow -> EnsureLabel). Time.frameCount makes "one
        // per frame" hold even if a second Tick ever landed inside the same frame; pass 2 already skips
        // every row pass 1 did not mark ready, so a label deferred here cannot delay a countdown that was
        // already running in an earlier frame.
        int frame = UnityEngine.Time.frameCount;
        if (RowAdmission.IsNewFrame(_admissionFrame, frame))
        {
            _admissionFrame = frame;
            _admission = default;
        }

        int created = 0;

        // Pass 1: keep every label bound to its native name and sync the column-independent layout
        // (mirrored scale, font fit, rect style, point anchor).
        for (int i = 0; i < Rows.Count; i++)
        {
            TimerSlotRow row = Rows[i];
            RowReady[i] = false;
            try
            {
                if (row.Kind == TimerKind.MeleeCharge && !GearSampler.CanReadMelee(_player, row.Item))
                {
                    // The previous path reset/hid this row after preparing it. Do that same
                    // reset/hide first, without allocating or rebinding an unusable label.
                    row.Tracker?.Reset();
                    row.Hide();
                    TimerPerfDiagnostics.Note(TimerPerfCounter.Skip);
                    continue;
                }

                bool hadLabel = row.HasLabel;
                // Existing labels keep the old rebind/grace/hide path. Only defer creation
                // of a label that could not be painted this frame.
                if (!TimerRowWorkPolicy.ShouldPrepare(hadLabel, row.Kind, Plugin.KindEnabled(row.Kind)))
                {
                    if (row.Kind == TimerKind.ScannerRecharge)
                    {
                        row.ScannerLogActive = false;
                        row.Tracker?.Reset();
                    }
                    row.Hide();
                    TimerPerfDiagnostics.Note(TimerPerfCounter.Skip);
                    continue;
                }

                long phase = TimerPerfDiagnostics.Stamp();
                bool prepared = PrepareRow(row, now, style, ref _admission);
                TimerPerfDiagnostics.Mark(TimerPerfPhase.Prepare, phase);
                if (prepared && !hadLabel && row.HasLabel)
                    created++;

                if (!prepared)
                {
                    // The native name can be unusable for a frame while the HUD swaps its siblings. Keep the
                    // label (and its last painted value) for the bounded grace window instead of blanking it
                    // for one frame; after that the row hides exactly as before.
                    if (!row.HoldThroughAnchorLoss(now))
                    {
                        row.Hide();
                    }
                    AdvanceScannerWithoutAnchor(row, now, policy);
                    continue;
                }
                row.NoteAnchorPresent();

                RowReady[i] = true;
                phase = TimerPerfDiagnostics.Stamp();
                row.SyncLayout(style);
                TimerPerfDiagnostics.Mark(TimerPerfPhase.Layout, phase);
            }
            catch (Exception error)
            {
                DropRow(row, error);
            }
        }

        if (created > 0)
            ReportCreatedLabels(created, frame);

        // Pass 2: paint this frame's text / colour / mesh, so the glyph widths below are the widths that
        // are really on screen this frame.
        for (int i = 0; i < Rows.Count; i++)
        {
            if (!RowReady[i])
                continue;
            TimerSlotRow row = Rows[i];
            try
            {
                long phase = TimerPerfDiagnostics.Stamp();
                if (!PaintRow(row, now, style, policy))
                    row.Hide();
                TimerPerfDiagnostics.Mark(TimerPerfPhase.Paint, phase);
            }
            catch (Exception error)
            {
                DropRow(row, error);
            }
        }

        // Pass 3: collect the votes for the shared left edge, decide it once, then place every row.
        int votes = 0;
        for (int i = 0; i < Rows.Count; i++)
        {
            if (!RowReady[i] || votes >= ColumnEdges.Length)
                continue;
            TimerSlotRow row = Rows[i];
            try
            {
                long phase = TimerPerfDiagnostics.Stamp();
                bool measured = row.TryMeasureColumnVote(style, out float edge, out float width, out float gap);
                TimerPerfDiagnostics.Mark(TimerPerfPhase.Measure, phase);
                if (!measured)
                    continue;
                ColumnEdges[votes] = edge;
                ColumnWidths[votes] = width;
                ColumnGaps[votes] = gap;
                votes++;
            }
            catch (Exception error)
            {
                DropRow(row, error);
            }
        }

        // One shared left edge for every label of this frame: the widest label under the leftmost native
        // name decides, so no label can reach any name. NaN means "not measurable this frame", and every
        // row then keeps the per-row fallback (fail-closed).
        float columnWorld = TimerLayout.TryColumnLeftEdge(ColumnEdges, ColumnWidths, ColumnGaps, votes, out float left)
            ? left
            : float.NaN;

        for (int i = 0; i < Rows.Count; i++)
        {
            if (!RowReady[i])
                continue;
            TimerSlotRow row = Rows[i];
            try
            {
                long phase = TimerPerfDiagnostics.Stamp();
                row.PlaceOnColumn(style, columnWorld);
                TimerPerfDiagnostics.Mark(TimerPerfPhase.Place, phase);
            }
            catch (Exception error)
            {
                DropRow(row, error);
            }
        }
    }

    private static void DropRow(TimerSlotRow row, Exception error)
    {
        row.Invalidate();
        Items.Remove(row.Slot);
        _slotsDirty = true;
        if (_log.HasWarnBudget)
            _log.Warn("[hud] slot " + row.Slot + " read failed: " + error.GetType().Name);
    }

    // Resolves the native name and keeps the label instance bound to it. The label is created here so
    // its RectTransform exists before the shared column is projected into it.
    //
    // The frame's creation budget is handed down by ref, because this is the only path that reaches
    // CreateLabel. A row that already owns a label, and a rebind of that label, never touch it.
    private static bool PrepareRow(TimerSlotRow row, float now, TimerStyle style, ref RowAdmission admission)
    {
        PUI_InventoryItem ui = row.UiItem;
        if (ui == null || !TimerSlotRow.IsAlive(ui.gameObject))
            return false;

        TextMeshPro anchor = ResolveName(ui);
        if (anchor == null)
            return false;
        return row.EnsureLabel(anchor, style, now, ref admission);
    }

    // Bounded evidence that the budget paces the REAL TextMeshPro creation: at most one line per frame
    // that created a label (never one per row), capped for the session and only while the info budget
    // lasts. The frame number is printed so the pacing can be read straight out of the log, e.g.
    // `labels created=1 frame=91838 budget=1/frame` on four consecutive frames.
    private const int CreatedLabelLogCap = 8;

    private static void ReportCreatedLabels(int created, int frame)
    {
        if (_log == null || _createdLabelLogs >= CreatedLabelLogCap || !_log.HasInfoBudget)
            return;
        _createdLabelLogs++;
        _log.Info("[hud] labels created=" + created + " frame=" + frame
                  + " budget=" + RowAdmission.RowsPerFrame + "/frame.");
    }

    private static void AdvanceScannerWithoutAnchor(TimerSlotRow row, float now, TimerPolicy policy)
    {
        if (row.Kind != TimerKind.ScannerRecharge || row.Tracker == null)
            return;
        if (!Plugin.KindEnabled(TimerKind.ScannerRecharge))
        {
            row.ScannerLogActive = false;
            row.Tracker?.Reset();
            return;
        }
        // BindItem/DetachItem owns teardown. A wrapper held through the bounded item-loss grace is
        // temporarily unreadable; do not reset a scanner session that can still finish on rebind.
        if (row.Item == null || !TimerSlotRow.IsAlive(row.Item))
            return;
        if (policy != null)
            row.Tracker.Policy = policy;
        TimerSample sample = GearSampler.Sample(TimerKind.ScannerRecharge, row.Item, row.Clock, now, _player);
        ReportScannerClock(row, sample);
        int completionsBefore = row.Tracker.Completions;
        row.Tracker.Observe(sample);
        if (row.Tracker.Completions > completionsBefore)
            PlayReadySound(row, now);
    }
    private static bool PaintRow(TimerSlotRow row, float now, TimerStyle style, TimerPolicy policy)
    {
        if (row.Kind == TimerKind.None || !Plugin.KindEnabled(row.Kind))
        {
            if (row.Kind == TimerKind.ScannerRecharge)
            {
                row.ScannerLogActive = false;
                row.Tracker?.Reset();
            }
            return false;
        }

        // GlueGun is a charge read-out, not a countdown: it owns no tracker and can never play the
        // ready cue, because a charge that is still being held is not a completion.
        if (row.Kind == TimerKind.GlueGunCharge)
        {
            if (row.Item == null)
                return false;
            TimerSample charge = GearSampler.Sample(row.Kind, row.Item, row.Clock, now);
            TimerRowView chargeView = TimerDisplayPolicy.ForGlueGun(
                policy,
                charge.Active,
                charge.ShotsKnown,
                charge.Shots,
                charge.ChargeElapsedKnown,
                charge.ChargeElapsed);
            row.Apply(chargeView, style, now);
            ReportRowDiagnostics(row, now);
            return true;
        }

        if (row.Item == null || row.Tracker == null)
            return false;

        if (policy != null)
            row.Tracker.Policy = policy;

        TimerSample sample = GearSampler.Sample(row.Kind, row.Item, row.Clock, now, _player);
        if (row.Kind == TimerKind.ScannerRecharge)
            ReportScannerClock(row, sample);
        if (row.Kind == TimerKind.MeleeCharge && !sample.InChargeState)
        {
            // Outside MWS_ChargeUp the melee row is gone: closing the session on this frame is what
            // stops a green READY - or any other leftover - from outliving the charge state.
            sample.Cancelled = true;
        }

        int before = row.Tracker.Completions;
        int suppressedBefore = row.Tracker.SuppressedCompletions;
        TimerRowView view = row.Tracker.Observe(sample);
        bool sessionSuppressed = row.Tracker.SuppressedCompletions > suppressedBefore;
        // The cue follows the tracker, never the painted view: a green magazine-full / BioTracker-ready
        // row is a native state, not an event, and can never make a sound.
        if (row.Tracker.Completions > before)
            PlayReadySound(row, now);

        TimerRowView display = ForKind(row, view, sample, sessionSuppressed, policy);
        // The idle RELOAD colour ramp and its blink read the bound weapon's own magazine pair that the
        // native row already shows: rounds in the magazine over this weapon's magazine capacity (4/12 is
        // 4 of 12). The reserve pool behind it is deliberately not the source - it changes when the
        // backpack does and it is not what the native left value means - so 0/12 goes red and blinks even
        // while the player still carries spare rounds, and a full pack can never brighten a 4/12 row.
        float? reloadLeft = null;
        if ((display.Tone == TimerRowTone.ReloadAvailable || display.Tone == TimerRowTone.ReloadEmpty)
            && (row.Slot == InventorySlot.GearStandard || row.Slot == InventorySlot.GearSpecial))
        {
            reloadLeft = TimerColor.ReserveRatio(sample.Clip, sample.MaxClip);
            ReportReloadLeft(row, sample, reloadLeft);
        }
        row.Apply(display, style, now, reloadLeft);
        ReportRowDiagnostics(row, now);
        return true;
    }

    // At most this many intermediate 10% bands are printed per row; the blink flip and the zero band are
    // always allowed through, so the end state can never be swallowed by the band cap.
    private const int ReloadLeftLogBands = 10;

    // Bounded, change-driven left-value evidence: one line per 10% band or blink transition, and only
    // while the shared info budget lasts. The live pool is printed for comparison only - it never decides
    // the colour or the blink.
    private static void ReportReloadLeft(TimerSlotRow row, TimerSample sample, float? leftRatio)
    {
        if (_log == null || !_log.HasInfoBudget)
            return;

        bool blink = leftRatio.HasValue && leftRatio.Value == 0f;
        int band = leftRatio.HasValue ? (int)(leftRatio.Value * 10f + 0.0001f) : -1;
        if (band < -1)
            band = -1;
        if (band > 10)
            band = 10;
        int key = 100 + (band + 1) * 2 + (blink ? 1 : 0);
        if (key == row.ReloadLogKey)
            return;
        if (band > 0 && row.ReloadLogCount >= ReloadLeftLogBands)
            return;

        row.ReloadLogKey = key;
        if (row.ReloadLogCount < ReloadLeftLogBands)
            row.ReloadLogCount++;
        string pool = sample.ReserveKnown ? sample.Reserve.ToString() : "unknown";
        _log.Info(() => "[reload] slot " + row.Slot + " left=" + sample.Clip + "/" + sample.MaxClip
            + " blink=" + (blink ? "True" : "False") + " pool=" + pool + ".");
    }

    // Which pure display rule owns this row. Every branch is decided by native state only.
    private static TimerRowView ForKind(TimerSlotRow row, TimerRowView view, TimerSample sample, bool sessionSuppressed, TimerPolicy policy)
    {
        string readyText = policy == null ? null : policy.ReadyText;
        bool overrunHidden = row.Tracker != null && row.Tracker.OverrunHidden;
        switch (row.Kind)
        {
            case TimerKind.Reload:
                return TimerDisplayPolicy.ForWeapon(
                    view, sample.Active, sample.ClipKnown, sample.Clip, sample.MaxClip,
                    sample.Cancelled, overrunHidden, sessionSuppressed, readyText);
            case TimerKind.ScannerRecharge:
            {
                bool scannerComplete = row.Tracker.ScannerComplete;
                return TimerDisplayPolicy.ForScanner(
                    view, !scannerComplete, sample.Cancelled, overrunHidden, sessionSuppressed, readyText);
            }
            case TimerKind.MeleeCharge:
                return TimerDisplayPolicy.ForMelee(
                    view, sample.InChargeState, sample.Done, sample.MeleeReleaseWarning, sample.Cancelled, readyText);
            default:
                return view;
        }
    }

    private static void ReportScannerClock(TimerSlotRow row, TimerSample sample)
    {
        if (!sample.Active || sample.Cancelled)
        {
            row.ScannerLogActive = false;
            return;
        }
        if (row.ScannerLogActive)
            return;
        row.ScannerLogActive = true;
        if (_log == null || !_log.HasInfoBudget)
            return;

        bool baseKnown = sample.ScannerBaseDuration > 0f
            && !float.IsNaN(sample.ScannerBaseDuration) && !float.IsInfinity(sample.ScannerBaseDuration);
        bool effectiveKnown = sample.ScannerModifierKnown && sample.ScannerEffectiveDuration > 0f
            && !float.IsNaN(sample.ScannerEffectiveDuration) && !float.IsInfinity(sample.ScannerEffectiveDuration);
        string baseText = baseKnown ? sample.ScannerBaseDuration.ToString("0.###") : "unknown";
        string modifierText = baseKnown && effectiveKnown
            ? (sample.ScannerEffectiveDuration / sample.ScannerBaseDuration).ToString("0.###")
            : "unknown";
        string effectiveText = effectiveKnown ? sample.ScannerEffectiveDuration.ToString("0.###") : "unknown";
        string remainingText = sample.RemainingKnown ? sample.Remaining.ToString("0.###") : "--";
        _log.Info("[hud] scanner clock base=" + baseText + " modifier=" + modifierText
                  + " effective=" + effectiveText + " remaining=" + remainingText + ".");
    }

    // Bounded, once-per-row diagnostics: why a label stayed hidden, and the delayed visible sample that
    // proves a row really reached the screen with glyphs.
    private static void ReportRowDiagnostics(TimerSlotRow row, float now)
    {
        string invalidMesh = row.TakeInvalidMeshNote();
        if (invalidMesh != null && _log.HasInfoBudget)
            _log.Info(invalidMesh + ".");

        string visibleSample = row.TakeVisibleSample(now);
        if (visibleSample != null && _log.HasInfoBudget)
            _log.Info(visibleSample + "; " + SafeGeometry(row) + ".");
    }

    // The green READY label and the sound share the same completion edge, so "one sound per completion" is
    // guaranteed by the tracker. Two rows completing on the same frame each post once.
    //
    // The cue is chosen by the editable map (Assets/Audio/ready-sounds.json, keyed by the cue name of this
    // row's timer kind): a native Wwise event, the character's own voice line through the game's
    // PlayerVoiceManager, a purely local WAV, or nothing. A failing custom cue is reported once and then
    // falls back to the native ReadySoundEvent, so a broken file can never mute a real completion.
    private static void PlayReadySound(TimerSlotRow row, float now)
    {
        bool enabled = Plugin.PlayReadySound != null && Plugin.PlayReadySound.Value;
        if (!enabled)
        {
            if (_log.HasInfoBudget)
                _log.Info("[hud] slot " + row.Slot + " completed; ready cue disabled.");
            return;
        }

        string cue = TimerKindRules.CueName(row.Kind);
        bool custom = Plugin.CustomReadySounds == null || Plugin.CustomReadySounds.Value;
        ReadyCueEntry entry = custom && cue != null ? Plugin.ReadySounds.For(cue) : ReadyCueEntry.Native();

        bool posted = false;
        switch (entry.Source)
        {
            case ReadyCueSource.None:
                if (_log.HasInfoBudget)
                    _log.Info("[hud] slot " + row.Slot + " completed; cue '" + (cue ?? "default") + "' is silenced by the cue map.");
                return;
            case ReadyCueSource.PlayerVoice:
                posted = PostCharacterVoice(entry, row);
                if (!posted && ReadySoundPlayer.ShouldWarn("voice:" + entry.EventName))
                    WarnOnce("[sound] character voice '" + entry.EventName + "' is unavailable; using the native ready event.");
                break;
            case ReadyCueSource.WwiseEvent:
                posted = PostEvent(Plugin.ResolveNamedEvent(entry.EventName), row);
                if (!posted && ReadySoundPlayer.ShouldWarn("wwise:" + entry.EventName))
                    WarnOnce("[sound] Wwise event '" + entry.EventName + "' is unavailable; using the native ready event.");
                break;
            case ReadyCueSource.WavFile:
                posted = PlayLocalWav(entry, row);
                if (!posted && ReadySoundPlayer.ShouldWarn("wav:" + entry.WavFile))
                    WarnOnce("[sound] " + entry.WavFile + " is unusable; using the native ready event.");
                break;
            default:
                break;
        }

        if (!posted)
            posted = PostEvent(Plugin.ReadySoundId, row);

        if (_log.HasInfoBudget)
            _log.Info("[hud] slot " + row.Slot + " completed; ready cue " + (posted ? "posted" : "unavailable")
                      + " (" + entry.Source + ") at " + now.ToString("0.00") + ".");
    }

    private static void WarnOnce(string message)
    {
        if (_log != null && _log.HasWarnBudget)
            _log.Warn(message);
    }

    // The character voice cue has two routes, and the configured audience picks one. Both live in
    // Audio/CharacterVoice, which is the single place in this assembly that makes a character speak: the ready
    // line and the alarm-door call share it, so "the replicated voice action exists in exactly one place" stays
    // a true statement about the code instead of a coincidence of file layout.
    //
    // LocalOnly plays on this client's own PlayerVoice; Everyone hands the line to the game's voice manager,
    // which replicates it. A local line that cannot be spoken returns false, and the caller then falls back to
    // the native ready event - which is also local and is audible.
    private static bool PostCharacterVoice(ReadyCueEntry entry, TimerSlotRow row)
    {
        uint eventId = Plugin.ResolveNamedEvent(entry.EventName);
        if (eventId == 0u)
            return false;

        bool local = ReadyCueAudiencePolicy.PostsVoiceLocally(Plugin.Audience, entry.Source);
        string failure;
        bool spoken = local
            ? CharacterVoice.TrySpeakLocally(_player, eventId, out failure)
            : CharacterVoice.TrySpeakToEveryone(_player, eventId, out failure);

        if (spoken)
        {
            if (_log.HasInfoBudget)
            {
                _log.Info("[sound] slot " + row.Slot + " voice cue '" + entry.EventName + "' "
                          + (local ? "said on the local voice." : "handed to the game voice system."));
            }
            return true;
        }

        if (_log.HasWarnBudget)
        {
            _log.Warn("[sound] slot " + row.Slot + " voice cue '" + entry.EventName + "' unavailable (" + failure
                      + "); using the native ready event.");
        }
        return false;
    }

    // A user WAV: decoded from <plugin>/Assets/Audio and played locally as a 2D one-shot. Nothing is sent
    // over the network and no game field is touched.
    private static bool PlayLocalWav(ReadyCueEntry entry, TimerSlotRow row)
    {
        if (!ReadySoundPlayer.TryPlay(entry.WavFile, entry.Volume, out string reason))
        {
            if (ReadySoundPlayer.ShouldWarn("wav-reason:" + entry.WavFile))
                WarnOnce("[sound] " + entry.WavFile + ": " + reason);
            return false;
        }
        if (_log.HasInfoBudget)
            _log.Info("[sound] slot " + row.Slot + " played local cue " + entry.WavFile + ".");
        return true;
    }

    // One native Wwise event, on the player 2D emitter first and then on the global post. Every id used
    // here is a real AK.EVENTS member (verified against Wwise-ASM) or this map's verified symbols.
    private static bool PostEvent(uint eventId, TimerSlotRow row)
    {
        if (!NativeRules.ShouldPostReadyCue(true, eventId))
            return false;

        bool posted = false;
        try
        {
            CellSoundPlayer sound = _player == null ? null : _player.Sound;
            if (sound != null)
            {
                sound.Post(eventId, true);
                posted = true;
            }
        }
        catch (Exception error)
        {
            if (_log.HasWarnBudget)
                _log.Warn("[sound] player 2D post failed: " + error.GetType().Name);
        }

        if (posted)
            return true;

        try
        {
            if (CellSound.Current != null)
            {
                CellSound.Post(eventId);
                return true;
            }
        }
        catch (Exception error)
        {
            if (_log.HasWarnBudget)
                _log.Warn("[sound] global post failed: " + error.GetType().Name);
        }
        return false;
    }

    // The native object name, for the log line only; a destroyed object must never throw here.
    private static string SafeName(UnityEngine.Object native)
    {
        try
        {
            return native == null ? "-" : native.name;
        }
        catch
        {
            return "?";
        }
    }

    // Geometry for the one-shot "drawn" line. The row already guards every native read; this only keeps
    // a destroyed wrapper from throwing into the pump.
    private static string SafeGeometry(TimerSlotRow row)
    {
        try
        {
            return row.DescribeGeometry();
        }
        catch (Exception error)
        {
            return "geometry=?(" + error.GetType().Name + ")";
        }
    }

    private static TextMeshPro ResolveName(PUI_InventoryItem item)
    {
        try
        {
            TextMeshPro selected = item.m_selected_archetypeName;
            TextMeshPro slim = item.m_slim_archetypeName;
            bool selectedOn = TimerSlotRow.IsAlive(selected) && selected.gameObject.activeInHierarchy;
            bool slimOn = TimerSlotRow.IsAlive(slim) && slim.gameObject.activeInHierarchy;

            switch (item.CurrentState)
            {
                case ePUI_InventortyItemState.Selected:
                    if (selectedOn)
                        return selected;
                    return slimOn ? slim : null;
                case ePUI_InventortyItemState.Slim:
                    if (slimOn)
                        return slim;
                    return selectedOn ? selected : null;
                case ePUI_InventortyItemState.Empty:
                    return null;
                default:
                    if (selectedOn)
                        return selected;
                    return slimOn ? slim : null;
            }
        }
        catch
        {
            return null;
        }
    }

    private static TimerSlotRow FindRow(InventorySlot slot)
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            if (Rows[i].Slot == slot)
                return Rows[i];
        }
        return null;
    }

    private static void RemoveRow(InventorySlot slot)
    {
        for (int i = Rows.Count - 1; i >= 0; i--)
        {
            if (Rows[i].Slot != slot)
                continue;
            Rows[i].DestroyLabel();
            Rows.RemoveAt(i);
        }
        Items.Remove(slot);
    }

    private static void HideRows()
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            try
            {
                Rows[i].Hide();
            }
            catch (Exception error)
            {
                if (_log != null && _log.HasWarnBudget)
                    _log.Warn("[hud] hide failed: " + error.GetType().Name);
            }
        }
    }

    private static void ResetScannerTrackers()
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            TimerSlotRow row = Rows[i];
            if (row.Kind != TimerKind.ScannerRecharge || row.Tracker == null)
                continue;
            row.Tracker.Reset();
            row.ScannerLogActive = false;
        }
    }
    private static void AdvanceScannerRowsWithoutAnchor(float now, TimerPolicy policy)
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            TimerSlotRow row = Rows[i];
            try { AdvanceScannerWithoutAnchor(row, now, policy); }
            catch (Exception error) { DropRow(row, error); }
        }
    }
    // Empty state is a no-op: no clear, no rescan churn, no log line. This runs from a per-frame
    // native postfix, so an empty row set must cost nothing.
    private static void ResetRows(string reason)
    {
        _slotsDirty = true;
        if (Rows.Count == 0 && Items.Count == 0)
            return;

        int count = Rows.Count;
        for (int i = 0; i < count; i++)
        {
            try
            {
                Rows[i].Invalidate();
            }
            catch (Exception error)
            {
                if (_log != null && _log.HasWarnBudget)
                    _log.Warn("[hud] reset failed: " + error.GetType().Name);
            }
        }
        Items.Clear();

        // Deduplicated: one line per distinct (reason, row count), never one per native invocation.
        if (!ResetLogGate.ShouldLog(count, reason))
            return;
        if (_log != null && _log.HasInfoBudget)
            _log.Info("[hud] rows reset (" + reason + "), rows=" + count + ".");
    }

    private static void DestroyRows()
    {
        for (int i = 0; i < Rows.Count; i++)
        {
            try
            {
                Rows[i].DestroyLabel();
            }
            catch (Exception error)
            {
                if (_log != null && _log.HasWarnBudget)
                    _log.Warn("[hud] destroy failed: " + error.GetType().Name);
            }
        }
        Rows.Clear();
        Items.Clear();
        _slotsDirty = true;
        ResetLogGate.Reset();
    }

    internal static int LiveLabelCount
    {
        get
        {
            int live = 0;
            for (int i = 0; i < Rows.Count; i++)
            {
                if (Rows[i].HasLabel)
                    live++;
            }
            return live;
        }
    }
}
