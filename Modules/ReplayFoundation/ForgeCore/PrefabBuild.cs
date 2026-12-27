#nullable disable warnings
using LevelGeneration;
using UnityEngine;

namespace HawReplayFoundation;

public sealed class PrefabBuild
{
	public LG_PrefabSpawner Spawner { get; }

	public GameObject? Built { get; internal set; }

	public PrefabBuild(LG_PrefabSpawner spawner)
	{
		Spawner = spawner;
	}
}
