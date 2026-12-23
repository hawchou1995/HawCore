namespace HawChow.StackProMax;

internal static class StackPolicy
{
	internal const int ResourcePackSlot = 4;

	internal const int ConsumableSlot = 5;

	internal const int DefaultStackLimit = 6;

	internal const int MaximumStackLimit = 999;

	internal const float ResourcePackAmmoPerStack = 20f;

	internal static StackKind KindForSlot(int slot)
	{
		return slot switch
		{
			4 => StackKind.ResourcePack, 
			5 => StackKind.Consumable, 
			_ => StackKind.None, 
		};
	}

	internal static float CapacityFor(StackKind kind, int stackLimit)
	{
		if (stackLimit < 1 || stackLimit > 999)
		{
			return 0f;
		}
		return kind switch
		{
			StackKind.ResourcePack => (float)stackLimit * 20f, 
			StackKind.Consumable => stackLimit, 
			_ => 0f, 
		};
	}

	internal static bool TryPlan(int slot, bool isHost, bool isPickupInteraction, bool featureEnabled, bool hasBackpackItem, bool itemIdsMatch, int stackLimit, float storedAmmo, float incomingAmmo, out StackPlan plan)
	{
		plan = default(StackPlan);
		StackKind stackKind = KindForSlot(slot);
		if (stackKind == StackKind.None || !isHost || !isPickupInteraction || !featureEnabled || !hasBackpackItem || !itemIdsMatch || !float.IsFinite(storedAmmo) || !float.IsFinite(incomingAmmo) || storedAmmo < 0f || incomingAmmo <= 0f)
		{
			return false;
		}
		float num = CapacityFor(stackKind, stackLimit);
		if (num <= 0f || storedAmmo >= num)
		{
			return false;
		}
		float num2 = storedAmmo + incomingAmmo;
		if (!float.IsFinite(num2) || num2 <= storedAmmo)
		{
			return false;
		}
		if (num2 <= num)
		{
			plan = new StackPlan(stackKind, num, num2, 0f, removeExistingItem: true);
			return true;
		}
		plan = new StackPlan(stackKind, num, num, num2 - num, removeExistingItem: false);
		return true;
	}
}
