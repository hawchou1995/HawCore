namespace HawChow.StackProMax;

internal readonly struct StackPlan
{
	internal StackKind Kind { get; }

	internal float Capacity { get; }

	internal float PickupAmmo { get; }

	internal float OverflowAmmo { get; }

	internal bool RemoveExistingItem { get; }

	internal StackPlan(StackKind kind, float capacity, float pickupAmmo, float overflowAmmo, bool removeExistingItem)
	{
		Kind = kind;
		Capacity = capacity;
		PickupAmmo = pickupAmmo;
		OverflowAmmo = overflowAmmo;
		RemoveExistingItem = removeExistingItem;
	}
}
