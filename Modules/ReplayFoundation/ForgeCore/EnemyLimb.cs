#nullable disable warnings
using Enemies;
using UnityEngine;

namespace HawReplayFoundation;

public readonly record struct EnemyLimb(Collider Collider, EnemyAgent Enemy);
