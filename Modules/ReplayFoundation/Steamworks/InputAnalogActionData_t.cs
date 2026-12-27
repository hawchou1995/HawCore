#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct InputAnalogActionData_t
{
	public EInputSourceMode eMode;

	public float x;

	public float y;

	public byte bActive;
}
