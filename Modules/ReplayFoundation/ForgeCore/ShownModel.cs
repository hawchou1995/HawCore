#nullable disable warnings
using UnityEngine;

namespace HawReplayFoundation;

public readonly struct ShownModel
{
	public ShownModelKind Kind { get; }

	public int Name { get; }

	public GameObject? Instance { get; }

	public Transform? On { get; }

	public object? Token { get; }

	internal ShownModel(ShownModelKind kind, int name, GameObject? instance, Transform? on, object? token)
	{
		Kind = kind;
		Name = name;
		Instance = instance;
		On = on;
		Token = token;
	}
}
