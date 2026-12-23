using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using CustomLobbyCode.Core;

namespace CustomLobbyCode
{
    /// <summary>
    /// Read-only access to the game's own data. Types are taken from the exact game assemblies (loaded on demand,
    /// with a short retry window) instead of scanning the whole AppDomain, so a clean BepInEx-only install works
    /// even when nothing else has touched SNet yet. No third-party mod type is ever looked up.
    /// </summary>
    internal static class Reflect
    {
        private const string SNetAssembly = "SNet_ASM";
        private const string ModulesAssembly = "Modules-ASM";

        private static readonly Dictionary<string, Assembly> AssemblyCache = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Type> TypeCache = new Dictionary<string, Type>(StringComparer.Ordinal);
        private static readonly Dictionary<string, DateTime> MissUntilUtc = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly object Gate = new object();
        private static readonly TimeSpan MissRetry = TimeSpan.FromSeconds(2);

        /// <summary>Exact assembly load; null until the runtime has it, retried after a short delay.</summary>
        public static Assembly Assembly(string simpleName)
        {
            lock (Gate)
            {
                if (AssemblyCache.TryGetValue(simpleName, out Assembly cached)) return cached;
                if (MissUntilUtc.TryGetValue(simpleName, out DateTime until) && DateTime.UtcNow < until) return null;
                Assembly loaded = null;
                try { loaded = System.Reflection.Assembly.Load(simpleName); }
                catch (Exception) { loaded = null; }
                if (loaded != null)
                {
                    AssemblyCache[simpleName] = loaded;
                    MissUntilUtc.Remove(simpleName);
                    return loaded;
                }
                MissUntilUtc[simpleName] = DateTime.UtcNow + MissRetry;
                return null;
            }
        }

        private static Type Find(string assemblyName, string typeName)
        {
            string key = assemblyName + "|" + typeName;
            lock (Gate)
            {
                if (TypeCache.TryGetValue(key, out Type cached)) return cached;
                if (MissUntilUtc.TryGetValue(key, out DateTime until) && DateTime.UtcNow < until) return null;
            }

            Type found = null;
            Assembly assembly = Assembly(assemblyName);
            if (assembly != null)
            {
                try { found = assembly.GetType(typeName, throwOnError: false); }
                catch (Exception) { found = null; }
            }

            lock (Gate)
            {
                if (found != null)
                {
                    TypeCache[key] = found;
                    MissUntilUtc.Remove(key);
                    return found;
                }
                MissUntilUtc[key] = DateTime.UtcNow + MissRetry;
            }
            return null;
        }

        public static Type SNet => Find(SNetAssembly, "SNetwork.SNet");
        public static Type SNetLobby => Find(SNetAssembly, "SNetwork.SNet_Lobby");
        // SNet.Slots returns SNetwork.SNet_PlayerSlotManager (verified with Cecil against the local interop).
        public static Type SNetPlayerSlotManager => Find(SNetAssembly, "SNetwork.SNet_PlayerSlotManager");
        public static Type RundownManager => Find(ModulesAssembly, "RundownManager");
        public static Type RundownDataBlock => Find(ModulesAssembly, "GameData.RundownDataBlock");
        public static Type GameSetupDataBlock => Find(ModulesAssembly, "GameData.GameSetupDataBlock");
        public static Type BlockBase => Find(ModulesAssembly, "GameData.GameDataBlockBase`1");

        public static PropertyInfo StaticProperty(Type type, string name)
        {
            if (type == null) return null;
            try { return type.GetProperty(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy); }
            catch (AmbiguousMatchException) { return null; }
        }

        /// <summary>Instance method lookup on an interop type (used for the slot permission checks).</summary>
        public static MethodInfo InstanceMethod(Type type, string name, params Type[] parameters)
        {
            if (type == null) return null;
            try
            {
                return type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, parameters, null);
            }
            catch (AmbiguousMatchException)
            {
                return null;
            }
        }

        public static MethodInfo StaticMethod(Type type, string name, params Type[] parameters)
        {
            if (type == null) return null;
            try
            {
                return type.GetMethod(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy,
                    null, parameters, null);
            }
            catch (AmbiguousMatchException)
            {
                return null;
            }
        }

        public static object StaticValue(Type type, string propertyName)
        {
            PropertyInfo property = StaticProperty(type, propertyName);
            if (property == null) return null;
            try { return property.GetValue(null); }
            catch (Exception) { return null; }
        }

        public static object Member(object instance, string name)
        {
            if (instance == null || string.IsNullOrEmpty(name)) return null;
            Type type = instance.GetType();
            while (type != null)
            {
                try
                {
                    PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    if (property != null) return property.GetValue(instance);
                    FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    if (field != null) return field.GetValue(instance);
                }
                catch (Exception) { return null; }
                type = type.BaseType;
            }
            return null;
        }

        public static string Text(object value)
        {
            if (value == null) return null;
            if (value is string text) return text;
            try
            {
                MethodInfo implicitOperator = value.GetType().GetMethod("op_Implicit", BindingFlags.Public | BindingFlags.Static, null, new[] { value.GetType() }, null);
                if (implicitOperator != null && implicitOperator.ReturnType == typeof(string))
                {
                    return (string)implicitOperator.Invoke(null, new[] { value });
                }
            }
            catch (Exception) { }
            try { return value.ToString(); }
            catch (Exception) { return null; }
        }

        public static int? Int(object value)
        {
            if (value == null) return null;
            try
            {
                if (value is int i) return i;
                if (value is uint u) return u > int.MaxValue ? (int?)null : (int)u;
                if (value is long l) return l > int.MaxValue || l < int.MinValue ? (int?)null : (int)l;
                if (value is byte b) return b;
                if (value is short s) return s;
                return Convert.ToInt32(value, CultureInfo.InvariantCulture);
            }
            catch (Exception) { return null; }
        }

        public static bool? Bool(object value)
        {
            if (value is bool b) return b;
            return null;
        }

        public static int? Count(object collection)
        {
            if (collection == null) return null;
            if (collection is Array array) return array.Length;
            int? count = Int(Member(collection, "Count"));
            if (count.HasValue) return count;
            return Int(Member(collection, "Length"));
        }
    }

    /// <summary>Builds a <see cref="LobbySnapshot"/> from the running game, degrading to nulls.</summary>
    internal static class GameProbe
    {
        public static LobbySnapshot ReadSnapshot()
        {
            var snapshot = new LobbySnapshot();

            // SNet.IsInLobby is the game's own gate: outside a lobby there is no id to copy, and a stale identifier
            // must never be reported as the current code.
            snapshot.IsInLobby = Reflect.Bool(Reflect.StaticValue(Reflect.SNet, "IsInLobby"));
            if (snapshot.IsInLobby != true) return snapshot;

            object lobby = Reflect.StaticValue(Reflect.SNet, "Lobby");
            if (lobby == null) return snapshot;

            snapshot.LobbyId = ReadLobbyId(lobby);
            if (snapshot.LobbyId == null) return snapshot;

            ReadSlots(snapshot, lobby);
            ReadExpedition(snapshot);
            snapshot.RundownKey = Reflect.Text(Reflect.StaticValue(Reflect.RundownManager, "ActiveRundownKey"));
            snapshot.BlockId = ReadBlockId(snapshot.RundownKey);
            if (snapshot.BlockId.HasValue) ReadBlock(snapshot, snapshot.BlockId.Value);
            return snapshot;
        }

        /// <summary>
        /// The lobby id the game reports right now, or null when it is not in a lobby or exposes none. Exactly the
        /// read the formatted path uses: one authoritative source, never a second identity.
        /// </summary>
        public static string ReadLobbyIdText()
        {
            if (Reflect.Bool(Reflect.StaticValue(Reflect.SNet, "IsInLobby")) != true) return null;
            object lobby = Reflect.StaticValue(Reflect.SNet, "Lobby");
            return lobby == null ? null : ReadLobbyId(lobby);
        }

        private static string ReadLobbyId(object lobby)
        {
            object identifier = Reflect.Member(lobby, "Identifier");
            if (identifier == null) return null;
            object id = Reflect.Member(identifier, "ID");
            string text = Reflect.Text(id);
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong value) && value == 0) return null;
            return text;
        }

        private static void ReadSlots(LobbySnapshot snapshot, object lobby)
        {
            try
            {
                // SNet_Lobby.Players is List<SNet_Player>; upstream counts only players whose IsBot is false.
                List<bool> isBot = ReadPlayerBotFlags(Reflect.Member(lobby, "Players"));
                if (isBot != null) snapshot.PlayerCount = LobbySlotMath.CountHumanPlayers(isBot);

                // SNet.Slots returns SNet_PlayerSlotManager: PlayerSlots and both permission checks are instance members.
                object slots = Reflect.StaticValue(Reflect.SNet, "Slots");
                if (slots == null) return;

                int? slotCount = Reflect.Count(Reflect.Member(slots, "PlayerSlots"));
                if (!slotCount.HasValue || slotCount.Value <= 0) return;

                MethodInfo botPermitted = Reflect.InstanceMethod(Reflect.SNetPlayerSlotManager, "IsBotPermittedInSlot", typeof(int));
                MethodInfo humanPermitted = Reflect.InstanceMethod(Reflect.SNetPlayerSlotManager, "IsHumanPermittedInSlot", typeof(int));
                if (botPermitted == null && humanPermitted == null)
                {
                    snapshot.MaxPlayerSlots = slotCount;
                    return;
                }

                var humans = new bool[slotCount.Value];
                var bots = new bool[slotCount.Value];
                for (int i = 0; i < slotCount.Value; i++)
                {
                    try { if (humanPermitted != null) humans[i] = (bool)humanPermitted.Invoke(slots, new object[] { i }); }
                    catch (Exception) { }
                    try { if (botPermitted != null) bots[i] = (bool)botPermitted.Invoke(slots, new object[] { i }); }
                    catch (Exception) { }
                }
                snapshot.MaxPlayerSlots = LobbySlotMath.CountPermittedSlots(humans, bots);
            }
            catch (Exception) { }
        }

        /// <summary>IsBot flags for an Il2Cpp List&lt;SNet_Player&gt;, or null when it cannot be read.</summary>
        private static List<bool> ReadPlayerBotFlags(object players)
        {
            int? count = Reflect.Count(players);
            if (!count.HasValue) return null;
            var flags = new List<bool>(count.Value);
            for (int i = 0; i < count.Value; i++)
            {
                object player = InvokeItem(players, i);
                flags.Add(Reflect.Bool(Reflect.Member(player, "IsBot")) == true);
            }
            return flags;
        }

        /// <summary>
        /// Same rule the game itself uses: tier = Descriptive.Prefix, number = expeditionIndex + 1,
        /// and SkipExpNumberInName decides whether the number is appended.
        /// </summary>
        private static void ReadExpedition(LobbySnapshot snapshot)
        {
            try
            {
                MethodInfo getActive = Reflect.StaticMethod(Reflect.RundownManager, "GetActiveExpeditionData");
                object active = getActive?.Invoke(null, null);
                if (active != null)
                {
                    int? index = Reflect.Int(Reflect.Member(active, "expeditionIndex"));
                    if (index.HasValue) snapshot.ExpeditionNumber = index.Value + 1;
                }
            }
            catch (Exception) { }

            try
            {
                object expedition = Reflect.StaticValue(Reflect.RundownManager, "ActiveExpedition");
                object descriptive = Reflect.Member(expedition, "Descriptive");
                if (descriptive == null) return;
                snapshot.ExpeditionName = Reflect.Text(Reflect.Member(descriptive, "PublicName"));
                snapshot.ExpeditionPrefix = Reflect.Text(Reflect.Member(descriptive, "Prefix"));
                snapshot.SkipExpeditionNumber = Reflect.Bool(Reflect.Member(descriptive, "SkipExpNumberInName"));
            }
            catch (Exception) { }
        }

        private static uint? ReadBlockId(string rundownKey)
        {
            uint parsed;
            if (!string.IsNullOrEmpty(rundownKey) &&
                rundownKey.StartsWith("Local_", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(rundownKey.Substring("Local_".Length), NumberStyles.None, CultureInfo.InvariantCulture, out parsed) &&
                parsed != 0)
            {
                return parsed;
            }

            try
            {
                object setup = GetBlock(Reflect.GameSetupDataBlock, 1u);
                if (setup == null) return null;
                object ids = Reflect.Member(setup, "RundownIdsToLoad");
                int? count = Reflect.Count(ids);
                if (!count.HasValue || count.Value != 1) return null;
                object id = InvokeItem(ids, 0);
                int? value = Reflect.Int(id);
                return value.HasValue && value.Value != 0 ? (uint)value.Value : (uint?)null;
            }
            catch (Exception) { return null; }
        }

        private static object InvokeItem(object list, int index)
        {
            if (list == null) return null;
            try
            {
                MethodInfo item = list.GetType().GetMethod("get_Item", BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(int) }, null);
                if (item != null) return item.Invoke(list, new object[] { index });
            }
            catch (Exception) { }
            return Reflect.Member(list, "Item");
        }

        private static void ReadBlock(LobbySnapshot snapshot, uint id)
        {
            try
            {
                Type blockType = Reflect.RundownDataBlock;
                if (blockType == null) return;

                MethodInfo hasBlock = Reflect.StaticMethod(blockType, "HasBlock", typeof(uint));
                if (hasBlock != null && hasBlock.Invoke(null, new object[] { id }) is bool present && !present) return;

                MethodInfo getBlockName = Reflect.StaticMethod(blockType, "GetBlockName", typeof(uint));
                if (getBlockName != null) snapshot.BlockName = Reflect.Text(getBlockName.Invoke(null, new object[] { id }));

                object block = GetBlock(blockType, id);
                if (block == null) return;
                if (string.IsNullOrWhiteSpace(snapshot.BlockName)) snapshot.BlockName = Reflect.Text(Reflect.Member(block, "name"));
                object storytelling = Reflect.Member(block, "StorytellingData");
                if (storytelling != null) snapshot.BlockTitle = Reflect.Text(Reflect.Member(storytelling, "Title"));
            }
            catch (Exception) { }
        }

        /// <summary>GameDataBlockBase&lt;T&gt;.GetBlock(uint) on the game's own generic block base.</summary>
        private static object GetBlock(Type blockType, uint id)
        {
            Type baseType = Reflect.BlockBase;
            if (blockType == null || baseType == null) return null;
            try
            {
                Type closed = baseType.MakeGenericType(blockType);
                MethodInfo getBlock = Reflect.StaticMethod(closed, "GetBlock", typeof(uint));
                return getBlock?.Invoke(null, new object[] { id });
            }
            catch (Exception) { return null; }
        }
    }
}
