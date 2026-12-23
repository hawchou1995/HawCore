using System;
using UnityEngine;

namespace HawChow.DropItemEverywhere;

public sealed class UiProbeRunner : MonoBehaviour
{
	private static readonly float[] Delays = new float[3] { 15f, 35f, 55f };

	private float _startedAt = -1f;

	private int _next;

	public UiProbeRunner(IntPtr pointer)
		: base(pointer)
	{
	}

	private void Update()
	{
		Plugin.PollConfigReload();
		if (_next < Delays.Length)
		{
			if (_startedAt < 0f)
			{
				_startedAt = Time.realtimeSinceStartup;
			}
			else if (!(Time.realtimeSinceStartup - _startedAt < Delays[_next]))
			{
				int next = _next;
				_next++;
				Plugin.ReportUiProbe($"t+{Delays[next]:F0}s");
			}
		}
	}
}
