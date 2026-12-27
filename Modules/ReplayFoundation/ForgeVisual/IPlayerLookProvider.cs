#nullable disable warnings
using SNetwork;
using UnityEngine;

namespace HawReplayVisual;

public interface IPlayerLookProvider
{
	byte[]? Describe(SNet_Player player);

	ILookDress? Dress(byte[] description, Animator body);
}
