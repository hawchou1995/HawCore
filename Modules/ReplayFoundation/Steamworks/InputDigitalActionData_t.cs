#nullable disable warnings
using System.Runtime.InteropServices;

namespace HawReplaySteamworks;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct InputDigitalActionData_t
{
	public byte bState;

	public byte bActive;
}
