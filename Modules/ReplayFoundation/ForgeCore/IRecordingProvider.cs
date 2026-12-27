#nullable disable warnings
using UnityEngine;

namespace HawReplayFoundation;

public interface IRecordingProvider
{
	GameObject? Find(string key);

	bool Apply(string key, string? value);

	void Placed(string key);
}
