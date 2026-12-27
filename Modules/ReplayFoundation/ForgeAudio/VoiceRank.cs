#nullable disable warnings
namespace HawReplayAudio;

internal readonly record struct VoiceRank(int Priority, float Audibility, double Started, VoiceGroup Group = VoiceGroup.General);
