using System;
using UnityEngine;

namespace HawChow.DropItemEverywhere;

public sealed class ResourceContainerSlot : MonoBehaviour
{
	public ResourceContainerSlot(IntPtr pointer)
		: base(pointer)
	{
	}

	private void OnDestroy()
	{
		SlotRegistry.Unregister(this);
	}
}
