using System;
using Agents;
using BepInEx.Logging;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Player;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HawChow.DropItemEverywhere;

public sealed class PlacementController : MonoBehaviour
{
	private const float MinHoldSeconds = 0.05f;

	private const float MaxHoldSeconds = 3f;

	private const float ReleaseGraceSeconds = 0.25f;

	private const float AttemptCooldownSeconds = 0.75f;

	private const float ClearanceStepMeters = 0.05f;

	private const float FallbackHalfExtent = 0.12f;

	private static PlacementController _instance;

	private static bool _updateFailed;

	private static bool _inputProbed;

	private bool _containerArmed;

	private bool _containerConsumed;

	private float _containerCooldown;

	private float _containerHeldSeconds;

	private float _containerReleaseSeconds;

	private bool _placeArmed;

	private bool _placeConsumed;

	private float _placeHeldSeconds;

	private float _placeReleaseSeconds;
	private int _containerHeldTargetId;

	private int _containerHeldItemId;

	private bool _containerHoldIdentitySet;

	private int _placeTargetId;

	private int _placeHeldItemId;

	private bool _placeHoldIdentitySet;

	private bool _containerAwaitRelease;

	private bool _placeAwaitRelease;

	private int _agentBindFrame = -1;

	public LocalPlayerAgent Agent;

	internal static bool CanAcceptContainerIntent
	{
		get
		{
			PlacementController instance = _instance;
			if ((Object)(object)instance != (Object)null && instance._containerCooldown <= 0f)
			{
				if (instance._containerArmed)
				{
					return !instance._containerConsumed;
				}
				return true;
			}
			return false;
		}
	}

	internal static bool KeepConsumedContainerHoldSuppressed
	{
		get
		{
			PlacementController instance = _instance;
			if ((Object)(object)instance != (Object)null && instance._containerArmed)
			{
				return instance._containerConsumed;
			}
			return false;
		}
	}

	internal static bool ContainerCooldownActive
	{
		get
		{
			PlacementController instance = _instance;
			if ((Object)(object)instance != (Object)null)
			{
				return instance._containerCooldown > 0f;
			}
			return false;
		}
	}

	public PlacementController(IntPtr pointer)
		: base(pointer)
	{
	}

	internal static bool TryGetAgent(out LocalPlayerAgent agent)
	{
		agent = (((Object)(object)_instance == (Object)null) ? null : _instance.Agent);
		return (Object)(object)agent != (Object)null;
	}

	private void Awake()
	{
		if (DropPolicy.ShouldClaimOnAwake(HasValidCurrentInstance()))
		{
			_instance = this;
			_agentBindFrame = Time.frameCount;
		}
	}

	private void OnEnable()
	{
		TryRestoreIdentity();
	}

	private bool IsCurrentInstance()
	{
		return (Object)(object)_instance == (Object)(object)this;
	}

	private static bool HasValidCurrentInstance()
	{
		PlacementController current = _instance;
		if ((Object)(object)current == (Object)null || !current.isActiveAndEnabled)
		{
			return false;
		}
		// Only the same frame as Awake's AddComponent->Agent assignment may excuse a missing Agent.
		if ((Object)(object)current.Agent == (Object)null)
		{
			return DropPolicy.IsAgentBindWindowOpen(current._agentBindFrame, Time.frameCount);
		}
		return current.IsCurrentLocalAgent();
	}

	private bool IsCurrentLocalAgent()
	{
		try
		{
			LocalPlayerAgent agent = Agent;
			if ((Object)(object)agent == (Object)null || !((Agent)agent).IsLocallyOwned)
			{
				return false;
			}
			PlayerAgent local = PlayerManager.GetLocalPlayerAgent();
			if ((Object)(object)local == (Object)null)
			{
				return false;
			}
			return ((Il2CppObjectBase)local).Pointer == ((Il2CppObjectBase)agent).Pointer;
		}
		catch (Exception)
		{
			return false;
		}
	}

	private void TryRestoreIdentity()
	{
		bool isCurrentInstance = IsCurrentInstance();
		bool hasValidCurrentInstance = HasValidCurrentInstance();
		bool isCurrentLocalAgent = !isCurrentInstance && !hasValidCurrentInstance && IsCurrentLocalAgent();
		if (DropPolicy.ShouldRestoreInstance(isCurrentInstance, hasValidCurrentInstance, isCurrentLocalAgent))
		{
			_instance = this;
		}
	}

	private void OnDisable()
	{
		if (IsCurrentInstance())
		{
			_instance = null;
			InterruptHolds();
			return;
		}
		ResetContainer();
		ResetPlace();
	}

	private void OnDestroy()
	{
		if (IsCurrentInstance())
		{
			_instance = null;
			HideAllFeedback();
			VanillaInteractionGuard.ResetIntent();
		}
		ResetContainer();
		ResetPlace();
	}

	private void OnApplicationFocus(bool hasFocus)
	{
		if (!hasFocus && IsCurrentInstance())
		{
			InterruptHolds();
		}
	}

	private void Update()
	{
		if (!IsCurrentInstance())
		{
			TryRestoreIdentity();
			if (!IsCurrentInstance())
			{
				return;
			}
		}
		try
		{
			UpdateFrame();
		}
		finally
		{
			InteractionPrompt.Pump();
		}
	}

	private void UpdateFrame()
	{
		//IL_0113: Unknown result type (might be due to invalid IL or missing references)
		//IL_011d: Expected I4, but got Unknown
		//IL_012b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0143: Expected I4, but got Unknown
		//IL_014d: Expected I4, but got Unknown
		//IL_015b: Expected I4, but got Unknown
		LocalPlayerAgent agent = Agent;
		bool contextActive = (Object)(object)agent != (Object)null && IsPlacementContextActive(agent);
		if (!contextActive || Time.deltaTime <= 0f)
		{
			if (_containerArmed || _placeArmed)
			{
				Plugin.Diag($"hold reset: agent={(Object)(object)agent != (Object)null} owned={(Object)(object)agent != (Object)null && ((Agent)agent).IsLocallyOwned} context={contextActive} deltaTime={Time.deltaTime:F4}");
			}
			InterruptHolds();
			return;
		}
		if (!_inputProbed)
		{
			_inputProbed = true;
			Plugin.Diag($"input probe: UnityEngine.Input reachable={DropItemKeys.Probe()} containerKey={(int)DropItemKeys.Container}/{DropItemKeys.Container} placeKey={(int)DropItemKeys.Place}/{DropItemKeys.Place}.");
			Plugin.ReportUiProbe("in-game");
		}
		try
		{
			UpdateContainer(agent);
			UpdatePlace(agent);
		}
		catch (Exception ex)
		{
			if (!_updateFailed)
			{
				_updateFailed = true;
				ManualLogSource logger = Plugin.Logger;
				if (logger != null)
				{
					logger.LogError((object)("Placement loop failed for this frame: " + ex));
				}
			}
		}
	}

	private static bool IsPlacementContextActive(LocalPlayerAgent agent)
	{
		try
		{
			return DropPolicy.CanRunPlacement(
				Application.isFocused,
				FocusStateManager.CurrentState == eFocusState.FPS,
				GameStateManager.CurrentStateName == eGameStateName.InLevel,
				((Agent)agent).IsLocallyOwned,
				((Agent)agent).Alive,
				IsDowned(agent));
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static bool IsDowned(LocalPlayerAgent agent)
	{
		try
		{
			PlayerLocomotion locomotion = ((PlayerAgent)agent).Locomotion;
			return (Object)(object)locomotion == (Object)null
				|| locomotion.WasCollected
				|| locomotion.m_currentStateEnum == PlayerLocomotion.PLOC_State.Downed;
		}
		catch (Exception)
		{
			return true;
		}
	}

	private void InterruptHolds()
	{
		_containerAwaitRelease = DropPolicy.UpdateReleaseLatch(
			_containerAwaitRelease, DropItemKeys.IsHeld(DropItemKeys.Container), interrupted: true);
		_placeAwaitRelease = DropPolicy.UpdateReleaseLatch(
			_placeAwaitRelease, DropItemKeys.IsHeld(DropItemKeys.Place), interrupted: true);
		HideAllFeedback();
		ResetContainer();
		ResetPlace();
		VanillaInteractionGuard.ResetIntent();
	}

	private void UpdateContainer(LocalPlayerAgent agent)
	{
		//IL_001f: Unknown result type (might be due to invalid IL or missing references)
		//IL_02db: Unknown result type (might be due to invalid IL or missing references)
		//IL_02e2: Unknown result type (might be due to invalid IL or missing references)
		//IL_01fc: Unknown result type (might be due to invalid IL or missing references)
		//IL_0203: Unknown result type (might be due to invalid IL or missing references)
		if (_containerCooldown > 0f)
		{
			_containerCooldown -= Time.deltaTime;
		}
		bool flag = DropItemKeys.IsHeld(DropItemKeys.Container);
		if (_containerAwaitRelease)
		{
			_containerAwaitRelease = DropPolicy.UpdateReleaseLatch(_containerAwaitRelease, flag, interrupted: false);
			if (_containerAwaitRelease)
			{
				HideAllFeedback();
				return;
			}
		}
		ItemEquippable item = (((Object)(object)((PlayerAgent)agent).Inventory == (Object)null) ? null : ((PlayerAgent)agent).Inventory.WieldedItem);
		InventorySlot inventorySlot;
		bool eligibleStoreItem = ItemDropper.TryGetInventorySlot(item, out inventorySlot) && ItemDropper.IsItemUsable(item);
		ContainerSlotState slot;
		Transform anchor;
		string reason;
		bool flag2 = TryGetDepositTarget(agent, item, out slot, out anchor, out reason);
		bool flag3 = VanillaInteractionGuard.ObserveStoreIntent(flag, flag2, eligibleStoreItem);
		bool flag4 = flag;
		if (flag4)
		{
			_containerReleaseSeconds = 0f;
		}
		else if (_containerArmed)
		{
			_containerReleaseSeconds += Time.deltaTime;
			if (DropPolicy.IsHoldCancelled(_containerReleaseSeconds, 0.25f))
			{
				if (DropPolicy.ShouldReportHoldCancelled(_containerConsumed))
				{
					Plugin.Diag($"E hold cancelled: the key stayed up {_containerReleaseSeconds:F2}s (progress {_containerHeldSeconds:F2}s).");
				}
				CancelContainer();
				return;
			}
			HideAllFeedback();
			return;
		}
		if (flag4)
		{
			if (!_containerArmed)
			{
				if (_containerCooldown > 0f || !flag3)
				{
					return;
				}
				_containerArmed = true;
				_containerConsumed = false;
				_containerHeldSeconds = 0f;
				_containerHoldIdentitySet = false;
				DescribePress(agent, "E");
			}
			if (_containerCooldown > 0f || _containerConsumed)
			{
				return;
			}
			if (!flag2)
			{
				_containerConsumed = true;
				VanillaInteractionGuard.CancelCurrentHold();
				HideAllFeedback();
				Plugin.Diag("E hold cancelled: " + reason);
				return;
			}
			int containerTargetId = ((Object)(object)slot.Marker != (Object)null) ? ((Object)slot.Marker).GetInstanceID() : 0;
			int containerItemId = ((Object)(object)item != (Object)null) ? ((Object)item).GetInstanceID() : 0;
			if (!_containerHoldIdentitySet || !DropPolicy.IsSameHoldIdentity(containerTargetId, containerItemId, _containerHeldTargetId, _containerHeldItemId))
			{
				_containerHoldIdentitySet = true;
				_containerHeldTargetId = containerTargetId;
				_containerHeldItemId = containerItemId;
				_containerHeldSeconds = 0f;
			}
			float num = Mathf.Clamp(Plugin.ContainerHoldSeconds.Value, 0f, 3f);
			_containerHeldSeconds = DropPolicy.NextHeldSeconds(_containerHeldSeconds, Time.deltaTime, flag, flag2);
			float fraction = DropPolicy.ProgressFraction(_containerHeldSeconds, num);
			DropPreview.Show(item, anchor.position, anchor.rotation);
			if (flag)
			{
				InteractionPrompt.Show(ItemName(item), UseBindingName(), fraction);
			}
			else
			{
				InteractionPrompt.Hide();
			}
			if (!(_containerHeldSeconds < num))
			{
				_containerConsumed = true;
				_containerCooldown = 0.75f;
				HideAllFeedback();
				if (ItemDropper.TryDropToContainer((PlayerAgent)(object)agent, slot, out var failure))
				{
					Plugin.Diag($"stored the carried item in container slot {slot.SlotIndex} after {_containerHeldSeconds:F2}s (E).");
				}
				else
				{
					Plugin.Diag("container deposit failed: " + failure);
				}
			}
		}
		else if (_containerCooldown <= 0f && flag2)
		{
			DropPreview.Show(item, anchor.position, anchor.rotation);
			InteractionPrompt.Hide();
		}
		else
		{
			HideAllFeedback();
		}
	}

	private void UpdatePlace(LocalPlayerAgent agent)
	{
		//IL_0071: Unknown result type (might be due to invalid IL or missing references)
		//IL_0229: Unknown result type (might be due to invalid IL or missing references)
		//IL_022a: Unknown result type (might be due to invalid IL or missing references)
		//IL_025b: Unknown result type (might be due to invalid IL or missing references)
		//IL_025c: Unknown result type (might be due to invalid IL or missing references)
		//IL_02a0: Unknown result type (might be due to invalid IL or missing references)
		ItemEquippable item = (((Object)(object)((PlayerAgent)agent).Inventory == (Object)null) ? null : ((PlayerAgent)agent).Inventory.WieldedItem);
		if (!DropPolicy.IsSurfacePlacementAllowed(Plugin.EnableSurfacePlacement.Value, ItemDropper.TryGetInventorySlot(item, out var _)))
		{
			if (_placeArmed)
			{
				if (DropPolicy.ShouldReportHoldCancelled(_placeConsumed))
				{
					Plugin.Diag(DropPolicy.DescribeSurfacePlacementDisabled(Plugin.EnableSurfacePlacement.Value, ItemName(item)));
				}
				HidePlacementFeedback();
				ResetPlace();
			}
			return;
		}
		bool flag = DropItemKeys.IsHeld(DropItemKeys.Place);
		if (_placeAwaitRelease)
		{
			_placeAwaitRelease = DropPolicy.UpdateReleaseLatch(_placeAwaitRelease, flag, interrupted: false);
			if (_placeAwaitRelease)
			{
				HidePlacementFeedback();
				return;
			}
		}
		if (DropPolicy.ShouldWaitForRelease(_placeArmed, _placeConsumed, flag))
		{
			return;
		}
		if (DropPolicy.ShouldEndFinishedPress(_placeArmed, _placeConsumed, flag))
		{
			_placeReleaseSeconds = 0f;
			HidePlacementFeedback();
			ResetPlace();
			return;
		}
		if (flag)
		{
			_placeReleaseSeconds = 0f;
		}
		else if (_placeArmed)
		{
			_placeReleaseSeconds += Time.deltaTime;
			if (DropPolicy.IsHoldCancelled(_placeReleaseSeconds, 0.25f))
			{
				Plugin.Diag($"G hold cancelled: the key stayed up {_placeReleaseSeconds:F2}s (progress {_placeHeldSeconds:F2}s).");
				CancelPlace();
				return;
			}
			HidePlacementFeedback();
			return;
		}
		if (!flag)
		{
			return;
		}
		if (!_placeArmed)
		{
			_placeArmed = true;
			_placeConsumed = false;
			_placeHeldSeconds = 0f;
			_placeHoldIdentitySet = false;
			DescribePress(agent, "G");
		}
		ItemEquippable item2 = (((Object)(object)((PlayerAgent)agent).Inventory == (Object)null) ? null : ((PlayerAgent)agent).Inventory.WieldedItem);
		if (!TryGetSurfaceTarget(agent, item2, out var position, out var rotation, out var surfaceId, out var reason))
		{
			_placeConsumed = true;
			HidePlacementFeedback();
			Plugin.Diag("G hold cancelled: " + reason);
			return;
		}
		int placeItemId = ((Object)(object)item2 != (Object)null) ? ((Object)item2).GetInstanceID() : 0;
		if (!_placeHoldIdentitySet || !DropPolicy.IsSameHoldIdentity(surfaceId, placeItemId, _placeTargetId, _placeHeldItemId))
		{
			_placeHoldIdentitySet = true;
			_placeTargetId = surfaceId;
			_placeHeldItemId = placeItemId;
			_placeHeldSeconds = 0f;
		}
		float num = Mathf.Clamp(Plugin.PlaceHoldSeconds.Value, 0.05f, 3f);
		_placeHeldSeconds = DropPolicy.NextHeldSeconds(_placeHeldSeconds, Time.deltaTime, flag, true);
		float fraction = DropPolicy.ProgressFraction(_placeHeldSeconds, num);
		DropPreview.Show(item2, position, rotation);
		InteractionPrompt.Show(ItemName(item2), PlaceBindingName(), fraction);
		if (!(_placeHeldSeconds < num))
		{
			_placeConsumed = true;
			HideAllFeedback();
			if (ItemDropper.TryDropToSurface((PlayerAgent)(object)agent, position, rotation, out var failure))
			{
				Plugin.Diag($"placed the carried item on a surface after {_placeHeldSeconds:F2}s (G) at {position} lift={SurfaceProbe.LastOffset:F2}m mask={SurfaceProbe.LastSource}.");
			}
			else
			{
				Plugin.Diag("surface placement failed: " + failure);
			}
		}
	}

	private static string ItemName(ItemEquippable item)
	{
		if (!((Object)(object)item == (Object)null))
		{
			return ((Item)item).PublicName;
		}
		return string.Empty;
	}

	private static string UseBindingName()
	{
		string value = Plugin.ContainerKey.Value;
		if (!string.IsNullOrEmpty(value))
		{
			return value.Trim().ToUpperInvariant();
		}
		return "E";
	}

	private static string PlaceBindingName()
	{
		string value = Plugin.PlaceKey.Value;
		if (!string.IsNullOrEmpty(value))
		{
			return value.Trim().ToUpperInvariant();
		}
		return "G";
	}

	private static void HideAllFeedback()
	{
		DropPreview.Hide();
		InteractionPrompt.Hide();
	}

	private static void HidePlacementFeedback()
	{
		DropPreview.Hide();
		InteractionPrompt.Hide();
	}

	private void DescribePress(LocalPlayerAgent agent, string key)
	{
		//IL_0054: Unknown result type (might be due to invalid IL or missing references)
		//IL_005b: Expected I4, but got Unknown
		//IL_00c3: Unknown result type (might be due to invalid IL or missing references)
		ItemEquippable val = (((Object)(object)((PlayerAgent)agent).Inventory == (Object)null) ? null : ((PlayerAgent)agent).Inventory.WieldedItem);
		InventorySlot inventorySlot;
		bool flag = ItemDropper.TryGetInventorySlot(val, out inventorySlot);
		string value = (((Object)(object)val == (Object)null) ? "null" : ((Item)val).PublicName);
		string value2 = (((Object)(object)val == (Object)null || ((Item)val).ItemDataBlock == null) ? "n/a" : ((int)((Item)val).ItemDataBlock.inventorySlot).ToString());
		string value3 = (flag ? ((object)inventorySlot).ToString() : "n/a");
		bool value4 = (Object)(object)((PlayerAgent)agent).Interaction != (Object)null && ((PlayerAgent)agent).Interaction.HasWorldInteraction;
		Plugin.Diag($"{key} pressed: focus={((PlayerAgent)agent).InputFilter} item={value} itemDataSlot={value2} recognized={flag} worldInteraction={value4} packUseActive={ItemDropper.IsPackUseActive(val)} carried={value3}");
	}

	private static bool TryGetDepositTarget(LocalPlayerAgent agent, ItemEquippable item, out ContainerSlotState slot, out Transform anchor, out string reason)
	{
		//IL_0051: Unknown result type (might be due to invalid IL or missing references)
		//IL_0059: Unknown result type (might be due to invalid IL or missing references)
		//IL_0085: Expected I4, but got Unknown
		//IL_008a: Unknown result type (might be due to invalid IL or missing references)
		slot = null;
		anchor = null;
		if (!SlotRegistry.TryGetSlotTarget((PlayerAgent)(object)agent, out var state, out var hit))
		{
			reason = "no container slot in reach";
			return false;
		}
		if (!ItemDropper.TryGetInventorySlot(item, out var inventorySlot))
		{
			reason = "the wielded item cannot be stored (item=" + (((Object)(object)item == (Object)null) ? "null" : ((Item)item).PublicName) + ")";
			return false;
		}
		bool slotHasMatchingAnchor = state.TryGetAnchor(inventorySlot, out anchor);
		if (!DropPolicy.CanDeposit((int)inventorySlot, slotHasMatchingAnchor, state.IsOpen, state.IsEmptyFor(), (Object)(object)item != (Object)null && item.AllowPlayerInteraction, ItemDropper.IsPackUseActive(item)))
		{
			reason = state.Describe(inventorySlot) + $" distance={hit.distance:F2}";
			return false;
		}
		slot = state;
		reason = null;
		return true;
	}

	private static bool TryGetSurfaceTarget(LocalPlayerAgent agent, ItemEquippable item, out Vector3 position, out Quaternion rotation, out int surfaceId, out string reason)
	{
		//IL_0001: Unknown result type (might be due to invalid IL or missing references)
		//IL_0006: Unknown result type (might be due to invalid IL or missing references)
		//IL_000c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0011: Unknown result type (might be due to invalid IL or missing references)
		//IL_0071: Unknown result type (might be due to invalid IL or missing references)
		//IL_0076: Unknown result type (might be due to invalid IL or missing references)
		//IL_007d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0082: Unknown result type (might be due to invalid IL or missing references)
		//IL_00af: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b0: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d4: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d5: Unknown result type (might be due to invalid IL or missing references)
		//IL_00db: Unknown result type (might be due to invalid IL or missing references)
		//IL_00e0: Unknown result type (might be due to invalid IL or missing references)
		//IL_00e5: Unknown result type (might be due to invalid IL or missing references)
		//IL_016e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0173: Unknown result type (might be due to invalid IL or missing references)
		//IL_0177: Unknown result type (might be due to invalid IL or missing references)
		//IL_017c: Unknown result type (might be due to invalid IL or missing references)
		//IL_017e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0185: Unknown result type (might be due to invalid IL or missing references)
		//IL_018c: Unknown result type (might be due to invalid IL or missing references)
		//IL_01c4: Unknown result type (might be due to invalid IL or missing references)
		//IL_01cb: Unknown result type (might be due to invalid IL or missing references)
		//IL_01d2: Unknown result type (might be due to invalid IL or missing references)
		//IL_01d9: Unknown result type (might be due to invalid IL or missing references)
		//IL_01df: Unknown result type (might be due to invalid IL or missing references)
		//IL_01e5: Unknown result type (might be due to invalid IL or missing references)
		//IL_021e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0225: Unknown result type (might be due to invalid IL or missing references)
		//IL_022f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0234: Unknown result type (might be due to invalid IL or missing references)
		//IL_0239: Unknown result type (might be due to invalid IL or missing references)
		//IL_023b: Unknown result type (might be due to invalid IL or missing references)
		//IL_023d: Unknown result type (might be due to invalid IL or missing references)
		//IL_023e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0243: Unknown result type (might be due to invalid IL or missing references)
		//IL_0253: Unknown result type (might be due to invalid IL or missing references)
		//IL_0254: Unknown result type (might be due to invalid IL or missing references)
		//IL_0265: Unknown result type (might be due to invalid IL or missing references)
		//IL_0287: Expected I4, but got Unknown
		//IL_02be: Unknown result type (might be due to invalid IL or missing references)
		//IL_02bf: Unknown result type (might be due to invalid IL or missing references)
		//IL_02c1: Unknown result type (might be due to invalid IL or missing references)
		//IL_02c6: Unknown result type (might be due to invalid IL or missing references)
		//IL_02d6: Unknown result type (might be due to invalid IL or missing references)
		//IL_02db: Unknown result type (might be due to invalid IL or missing references)
		//IL_02dd: Unknown result type (might be due to invalid IL or missing references)
		//IL_02e2: Unknown result type (might be due to invalid IL or missing references)
		//IL_02f2: Unknown result type (might be due to invalid IL or missing references)
		//IL_02f7: Unknown result type (might be due to invalid IL or missing references)
		//IL_02f9: Unknown result type (might be due to invalid IL or missing references)
		//IL_02fe: Unknown result type (might be due to invalid IL or missing references)
		//IL_033b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0340: Unknown result type (might be due to invalid IL or missing references)
		//IL_0342: Unknown result type (might be due to invalid IL or missing references)
		//IL_0347: Unknown result type (might be due to invalid IL or missing references)
		//IL_034e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0353: Unknown result type (might be due to invalid IL or missing references)
		//IL_0356: Unknown result type (might be due to invalid IL or missing references)
		//IL_035c: Unknown result type (might be due to invalid IL or missing references)
		position = Vector3.zero;
		rotation = Quaternion.identity;
		surfaceId = 0;
		if ((Object)(object)agent == (Object)null || (Object)(object)((PlayerAgent)agent).FPSCamera == (Object)null)
		{
			reason = "no camera";
			return false;
		}
		if (!ItemDropper.TryGetInventorySlot(item, out var inventorySlot))
		{
			reason = "the wielded item cannot be placed (item=" + (((Object)(object)item == (Object)null) ? "null" : ((Item)item).PublicName) + ")";
			return false;
		}
		Vector3 position2 = ((PlayerAgent)agent).FPSCamera.Position;
		Vector3 forward = ((PlayerAgent)agent).FPSCamera.Forward;
		float num = Mathf.Clamp(Plugin.SurfaceReachMeters.Value, 0.25f, 8f);
		int interactionLayerMask = SlotRegistry.InteractionLayerMask;
		int num2 = LayerManager.MASK_TRIPMINE_CAMERARAY & ~interactionLayerMask;
		RaycastHit val = default(RaycastHit);
		bool flag = Physics.Raycast(position2, forward, out val, num, num2, (QueryTriggerInteraction)1);
		string text = (flag ? "tripmine-mask" : "none");
		if (!flag)
		{
			flag = Physics.Raycast(position2 + forward * 0.6f, forward, out val, Mathf.Max(0.25f, num - 0.6f), ~interactionLayerMask, (QueryTriggerInteraction)1);
			text = (flag ? "all-layers-fallback" : "none");
		}
		if (!flag || (Object)(object)val.collider == (Object)null || val.collider.isTrigger)
		{
			SurfaceProbe.LastSource = text + (flag ? "(rejected)" : string.Empty);
			reason = "no surface in reach (probe=" + SurfaceProbe.LastSource + ")";
			return false;
		}
		surfaceId = ((Object)(object)val.collider).GetInstanceID();
		Vector3 val2 = val.normal;
		Vector3 normalized = val2.normalized;
		if (!DropPolicy.IsValidSurfaceNormal(normalized.x, normalized.y, normalized.z))
		{
			SurfaceProbe.LastSource = text + "(bad-normal)";
			reason = "surface normal is degenerate (probe=" + SurfaceProbe.LastSource + ")";
			return false;
		}
		if (!DropPolicy.IsSurfaceVisible(normalized.x, normalized.y, normalized.z, forward.x, forward.y, forward.z))
		{
			SurfaceProbe.LastSource = text + "(back-face)";
			reason = "the surface faces away from you, so it is the inside of something (probe=" + SurfaceProbe.LastSource + ")";
			return false;
		}
		Vector3 val3 = val.point - forward.normalized * 0.05f;
		val2 = val3 - position2;
		bool flag2 = val2.sqrMagnitude > 0.01f && Physics.Linecast(position2, val3, LayerManager.MASK_TRIPMINE_PLACEMENT_BLOCKERS);
		if (!DropPolicy.CanPlaceOnSurface((int)inventorySlot, hasSurfaceHit: true, surfaceFacesCamera: true, flag2, (Object)(object)item != (Object)null && item.AllowPlayerInteraction, ItemDropper.IsPackUseActive(item)))
		{
			SurfaceProbe.LastSource = text + (flag2 ? "(blocked)" : "(item-gate)");
			reason = "surface placement rejected (probe=" + SurfaceProbe.LastSource + ")";
			return false;
		}
		Vector3 val4 = Vector3.ProjectOnPlane(forward, normalized);
		if (val4.sqrMagnitude < 0.0001f)
		{
			val4 = Vector3.ProjectOnPlane(Vector3.forward, normalized);
		}
		if (val4.sqrMagnitude < 0.0001f)
		{
			val4 = Vector3.ProjectOnPlane(Vector3.right, normalized);
		}
		if (val4.sqrMagnitude < 0.0001f)
		{
			SurfaceProbe.LastSource = text + "(no-forward)";
			reason = "no stable rotation for this surface (probe=" + SurfaceProbe.LastSource + ")";
			return false;
		}
		rotation = Quaternion.LookRotation(val4.normalized, normalized);
		if (!TryFindClearSpot(val.point, normalized, rotation, EstimateItemHalfExtents(item), out position, out var lift, out reason))
		{
			return false;
		}
		SurfaceProbe.LastOffset = lift;
		SurfaceProbe.LastSource = text;
		reason = null;
		return true;
	}

	private static bool TryFindClearSpot(Vector3 hitPoint, Vector3 normal, Quaternion rotation, Vector3 halfExtents, out Vector3 position, out float lift, out string reason)
	{
		//IL_0030: Unknown result type (might be due to invalid IL or missing references)
		//IL_0036: Unknown result type (might be due to invalid IL or missing references)
		//IL_003b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0040: Unknown result type (might be due to invalid IL or missing references)
		//IL_0041: Unknown result type (might be due to invalid IL or missing references)
		//IL_0043: Unknown result type (might be due to invalid IL or missing references)
		//IL_0048: Unknown result type (might be due to invalid IL or missing references)
		//IL_004d: Unknown result type (might be due to invalid IL or missing references)
		//IL_00bc: Unknown result type (might be due to invalid IL or missing references)
		//IL_00bd: Unknown result type (might be due to invalid IL or missing references)
		//IL_00bf: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c4: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c9: Unknown result type (might be due to invalid IL or missing references)
		//IL_004f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0051: Unknown result type (might be due to invalid IL or missing references)
		//IL_0052: Unknown result type (might be due to invalid IL or missing references)
		//IL_0097: Unknown result type (might be due to invalid IL or missing references)
		//IL_0099: Unknown result type (might be due to invalid IL or missing references)
		float num = Mathf.Clamp(Plugin.SurfaceOffsetMeters.Value, 0.02f, 0.5f);
		float num2 = Mathf.Clamp(Plugin.ClearanceSearchMeters.Value, num, 2.5f);
		Vector3 val = halfExtents * 0.9f;
		for (float num3 = num; num3 <= num2 + 0.0001f; num3 += 0.05f)
		{
			Vector3 val2 = hitPoint + normal * num3;
			bool flag;
			try
			{
				flag = Physics.CheckBox(val2, val, rotation, LayerManager.MASK_TRIPMINE_PLACEMENT_BLOCKERS, (QueryTriggerInteraction)1);
			}
			catch (Exception ex)
			{
				ManualLogSource logger = Plugin.Logger;
				if (logger != null)
				{
					logger.LogError((object)("Clearance probe failed; falling back to the plain surface offset: " + ex));
				}
				flag = false;
			}
			if (!flag)
			{
				position = val2;
				lift = num3;
				reason = null;
				return true;
			}
		}
		position = hitPoint + normal * num;
		lift = num;
		reason = $"no clear space within {num2:F2} m of the surface, the item would clip (probe={SurfaceProbe.LastSource})";
		return false;
	}

	private static Vector3 EstimateItemHalfExtents(ItemEquippable item)
	{
		//IL_0000: Unknown result type (might be due to invalid IL or missing references)
		//IL_0005: Unknown result type (might be due to invalid IL or missing references)
		//IL_0010: Unknown result type (might be due to invalid IL or missing references)
		//IL_0015: Unknown result type (might be due to invalid IL or missing references)
		//IL_0016: Unknown result type (might be due to invalid IL or missing references)
		//IL_001b: Unknown result type (might be due to invalid IL or missing references)
		//IL_003e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0043: Unknown result type (might be due to invalid IL or missing references)
		//IL_0047: Unknown result type (might be due to invalid IL or missing references)
		//IL_004c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0050: Unknown result type (might be due to invalid IL or missing references)
		//IL_0055: Unknown result type (might be due to invalid IL or missing references)
		//IL_0059: Unknown result type (might be due to invalid IL or missing references)
		//IL_0060: Unknown result type (might be due to invalid IL or missing references)
		//IL_0068: Unknown result type (might be due to invalid IL or missing references)
		//IL_006f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0077: Unknown result type (might be due to invalid IL or missing references)
		//IL_007e: Unknown result type (might be due to invalid IL or missing references)
		//IL_008d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0094: Unknown result type (might be due to invalid IL or missing references)
		//IL_009c: Unknown result type (might be due to invalid IL or missing references)
		//IL_00a3: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ab: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b2: Unknown result type (might be due to invalid IL or missing references)
		//IL_0160: Unknown result type (might be due to invalid IL or missing references)
		//IL_0167: Unknown result type (might be due to invalid IL or missing references)
		//IL_016e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0175: Unknown result type (might be due to invalid IL or missing references)
		//IL_017c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0183: Unknown result type (might be due to invalid IL or missing references)
		//IL_018a: Unknown result type (might be due to invalid IL or missing references)
		//IL_018f: Unknown result type (might be due to invalid IL or missing references)
		//IL_01d8: Unknown result type (might be due to invalid IL or missing references)
		//IL_01e9: Unknown result type (might be due to invalid IL or missing references)
		//IL_01fa: Unknown result type (might be due to invalid IL or missing references)
		//IL_020b: Unknown result type (might be due to invalid IL or missing references)
		//IL_01d2: Unknown result type (might be due to invalid IL or missing references)
		//IL_00cf: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d5: Unknown result type (might be due to invalid IL or missing references)
		//IL_00e1: Unknown result type (might be due to invalid IL or missing references)
		//IL_00e7: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f3: Unknown result type (might be due to invalid IL or missing references)
		//IL_00f9: Unknown result type (might be due to invalid IL or missing references)
		//IL_010c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0113: Unknown result type (might be due to invalid IL or missing references)
		//IL_011f: Unknown result type (might be due to invalid IL or missing references)
		//IL_0126: Unknown result type (might be due to invalid IL or missing references)
		//IL_0132: Unknown result type (might be due to invalid IL or missing references)
		//IL_0139: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c2: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c4: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c5: Unknown result type (might be due to invalid IL or missing references)
		//IL_00c7: Unknown result type (might be due to invalid IL or missing references)
		Vector3 val = Vector3.zero;
		bool flag = false;
		try
		{
			Il2CppArrayBase<Renderer> componentsInChildren = ((Component)item).GetComponentsInChildren<Renderer>(true);
			Vector3 val2 = Vector3.zero;
			Vector3 val3 = Vector3.zero;
			Vector3 val5 = default(Vector3);
			Vector3 val6 = default(Vector3);
			for (int i = 0; i < componentsInChildren.Length; i++)
			{
				Renderer val4 = componentsInChildren[i];
				if (!((Object)(object)val4 == (Object)null))
				{
					Bounds bounds = val4.bounds;
					Vector3 center = bounds.center;
					Vector3 extents = bounds.extents;
					val5 = new Vector3(center.x - extents.x, center.y - extents.y, center.z - extents.z);
					val6 = new Vector3(center.x + extents.x, center.y + extents.y, center.z + extents.z);
					if (!flag)
					{
						val2 = val5;
						val3 = val6;
						flag = true;
					}
					else
					{
						val2 = new Vector3(Mathf.Min(val2.x, val5.x), Mathf.Min(val2.y, val5.y), Mathf.Min(val2.z, val5.z));
						val3 = new Vector3(Mathf.Max(val3.x, val6.x), Mathf.Max(val3.y, val6.y), Mathf.Max(val3.z, val6.z));
					}
				}
			}
			if (flag)
			{
				val = new Vector3(val3.x - val2.x, val3.y - val2.y, val3.z - val2.z);
			}
		}
		catch (Exception ex)
		{
			flag = false;
			ManualLogSource logger = Plugin.Logger;
			if (logger != null)
			{
				logger.LogError((object)("Failed to measure the carried item; using the default clearance box: " + ex));
			}
		}
		if (!flag)
		{
			return new Vector3(0.12f, 0.12f, 0.12f);
		}
		return new Vector3(DropPolicy.ClampHalfExtent(val.x * 0.5f), DropPolicy.ClampHalfExtent(val.y * 0.5f), DropPolicy.ClampHalfExtent(val.z * 0.5f));
	}

	private void CancelContainer()
	{
		HideAllFeedback();
		ResetContainer();
	}

	private void CancelPlace()
	{
		HideAllFeedback();
		ResetPlace();
	}

	private void ResetContainer()
	{
		_containerArmed = false;
		_containerConsumed = false;
		_containerHeldSeconds = 0f;
		_containerReleaseSeconds = 0f;
		_containerHoldIdentitySet = false;
		_containerHeldTargetId = 0;
		_containerHeldItemId = 0;
	}

	private void ResetPlace()
	{
		_placeArmed = false;
		_placeConsumed = false;
		_placeHeldSeconds = 0f;
		_placeReleaseSeconds = 0f;
		_placeHoldIdentitySet = false;
		_placeTargetId = 0;
		_placeHeldItemId = 0;
	}
}
