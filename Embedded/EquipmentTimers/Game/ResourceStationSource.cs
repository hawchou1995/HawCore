using System;
using System.Collections;
using System.Reflection;
using HawChow.EquipmentTimers.Timers;
using UnityEngine;

namespace HawChow.EquipmentTimers.Game;

// Optional, read-only bridge over an already-loaded provider's managed station registry.
internal sealed class ResourceStationSource
{
    private readonly string _assemblyName, _prefix;
    internal string Name => _assemblyName;
    private PropertyInfo _current, _stations, _root, _marker, _interact, _definition, _replicator, _state;
    private PropertyInfo _capacity, _cooldown, _dimension, _cap, _ammoStandard, _ammoSpecial, _medi, _tool;
    private PropertyInfo _timer, _hostRemaining;
    private FieldInfo _remaining, _signal, _enabled;
    private Type _ammoType, _mediType, _toolType;
    private BindingState _binding;
    private long _nextProbe;
    private bool _warned, _reportedRegistry;

    internal ResourceStationSource(string assemblyName, string prefix)
    {
        _assemblyName = assemblyName;
        _prefix = prefix;
    }

    private enum BindingState { Unknown, Ready, Unsupported }

    internal void ResetDiagnostics() => _reportedRegistry = false;

    internal bool TryGetStations(out IDictionary stations)
    {
        stations = null;
        try
        {
            if (_binding == BindingState.Unknown && Environment.TickCount64 >= _nextProbe)
            {
                _nextProbe = Environment.TickCount64 + 5000;
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (assembly.GetName().Name != _assemblyName) continue;
                    _binding = BindingState.Unsupported;
                    Bind(assembly);
                    _binding = BindingState.Ready;
                    break;
                }
            }
            if (_binding != BindingState.Ready) return false;
            object manager = _current.GetValue(null);
            stations = manager == null ? null : _stations.GetValue(manager) as IDictionary;
            if (!_reportedRegistry && stations?.Count > 0)
            {
                _reportedRegistry = true;
                Plugin.Instance?.Log.LogInfo($"[stations] source={Name} registry={stations.Count}");
            }
            return stations != null;
        }
        catch (Exception error)
        {
            Warn(error);
            return false;
        }
    }

    internal bool TryRead(object station, bool isHost, out StationSnapshot sample, out GameObject root,
        out GameObject marker, out Interact_Base interact, out int dimension)
    {
        sample = default;
        root = marker = null;
        interact = null;
        dimension = -1;
        if (_binding != BindingState.Ready || station == null) return false;
        Type type = station.GetType();
        StationKind kind;
        if (type == _ammoType) kind = StationKind.Ammo;
        else if (type == _mediType) kind = StationKind.Medical;
        else if (type == _toolType) kind = StationKind.Tool;
        else return false;

        try
        {
            if (_replicator.GetValue(station) == null) return false;
            object state = _state.GetValue(station);
            object def = _definition.GetValue(station);
            if (state == null || def == null) return false;

            root = _root.GetValue(station) as GameObject;
            if (root == null) return false;
            object rawDimension = _dimension.GetValue(def);
            if (rawDimension == null) return false;
            dimension = Convert.ToInt32(rawDimension);
            marker = ReadOptional(_marker, station) as GameObject;
            interact = ReadOptional(_interact, station) as Interact_Base;
            int current = (int)_remaining.GetValue(state);
            float signal = (float)_signal.GetValue(state);
            bool enabled = (bool)_enabled.GetValue(state);
            object limits = ReadOptional(_cap, def);
            float primary = ReadFloat(kind == StationKind.Ammo ? _ammoStandard : kind == StationKind.Medical ? _medi : _tool, limits);
            float secondary = kind == StationKind.Ammo ? ReadFloat(_ammoSpecial, limits) : float.NaN;
            float hostRemaining = float.NaN;
            if (enabled && isHost && current == 0 && signal > 0f)
            {
                object timer = ReadOptional(_timer, station);
                if (timer is UnityEngine.Object alive && alive != null)
                    hostRemaining = ReadFloat(_hostRemaining, timer);
            }
            sample = new StationSnapshot(kind, enabled, current, (int)_capacity.GetValue(def),
                (float)_cooldown.GetValue(def), signal, hostRemaining, primary, secondary);
            return true;
        }
        catch (Exception error)
        {
            Warn(error);
            return false;
        }
    }

    private void Bind(Assembly assembly)
    {
        Type manager = assembly.GetType(_prefix + "ResourceStationManager", true);
        Type station = assembly.GetType(_prefix + "ResourceStation", true);
        _ammoType = assembly.GetType(_prefix + "AmmoStation", true);
        _mediType = assembly.GetType(_prefix + "MediStation", true);
        _toolType = assembly.GetType(_prefix + "ToolStation", true);
        _current = Required(manager, "Current", BindingFlags.Public | BindingFlags.Static);
        _stations = Required(manager, "Stations", BindingFlags.NonPublic | BindingFlags.Instance);
        if (!typeof(IDictionary).IsAssignableFrom(_stations.PropertyType)) throw new InvalidOperationException("Unexpected station registry type");
        _root = Required(station, "GameObject");
        _definition = Required(station, "def");
        _replicator = Required(station, "StateReplicator");
        _state = Required(station, "State");
        _remaining = RequiredField(_state.PropertyType, "RemainingUseTime");
        _signal = RequiredField(_state.PropertyType, "CurrentCooldownTime");
        _enabled = RequiredField(_state.PropertyType, "Enabled");
        Type def = _definition.PropertyType;
        _dimension = Required(def, "DimensionIndex");
        _capacity = Required(def, "AllowedUseTimePerCooldown");
        _cooldown = Required(def, "CooldownTime");
        _marker = station.GetProperty("StationMarkerGO");
        _interact = Required(station, "Interact");
        _timer = station.GetProperty("Timer");
        _hostRemaining = _timer?.PropertyType.GetProperty("RemainingTime");
        _cap = def.GetProperty("SupplyUplimit");
        Type limits = _cap?.PropertyType;
        _ammoStandard = limits?.GetProperty("AmmoStandard");
        _ammoSpecial = limits?.GetProperty("AmmoSpecial");
        _medi = limits?.GetProperty("Medi");
        _tool = limits?.GetProperty("Tool");
    }

    private static PropertyInfo Required(Type type, string name, BindingFlags flags = BindingFlags.Public | BindingFlags.Instance)
        => type.GetProperty(name, flags) ?? throw new MissingMemberException(type.FullName, name);

    private static FieldInfo RequiredField(Type type, string name)
        => type.GetField(name) ?? throw new MissingMemberException(type.FullName, name);

    private object ReadOptional(PropertyInfo member, object owner)
    {
        if (owner == null || member == null) return null;
        try { return member.GetValue(owner); }
        catch (Exception error) { Warn(error); return null; }
    }

    private float ReadFloat(PropertyInfo member, object owner) => ReadOptional(member, owner) is float value ? value : float.NaN;

    private void Warn(Exception error)
    {
        if (_warned) return;
        _warned = true;
        Exception cause = error.InnerException ?? error;
        Plugin.Instance?.Log.LogWarning($"[stations] source={Name} read unavailable: {cause.GetType().Name}: {cause.Message}");
    }
}
