using System;
using System.Collections.Generic;
using System.Reflection;

namespace CoopPlay
{
    // Resolve the game's own Steamworks.NET only after it has initialized.
    // There are no Steam types in the plugin's metadata on Epic builds.
    internal sealed class SteamInvites : IDisposable
    {
        readonly Func<string, Type> resolve;
        readonly Type friends;

        public SteamInvites() : this(name => Type.GetType(name == "SteamManager"
            ? "SteamManager, Assembly-CSharp" : "Steamworks." + name + ", Assembly-CSharp-firstpass", false)) { }

        internal SteamInvites(Func<string, Type> resolve)
        {
            this.resolve = resolve;
            friends = resolve("SteamFriends");
        }
        object callback;
        public string Pending = JoinCode.Invitation(Environment.GetCommandLineArgs());
        public bool Available => callback != null;
        bool failed;

        public void Register()
        {
            if (failed || Available || friends == null) return;
            try
            {
                var manager = resolve("SteamManager");
                var ready = manager?.GetProperty("Initialized", BindingFlags.Public | BindingFlags.Static);
                if (ready == null || !(bool)ready.GetValue(null, null)) return;
                var message = resolve("GameRichPresenceJoinRequested_t");
                var create = resolve("Callback`1").MakeGenericType(message).GetMethod("Create");
                var handler = typeof(SteamInvites).GetMethod(nameof(OnJoin),
                    BindingFlags.NonPublic | BindingFlags.Instance).MakeGenericMethod(message);
                var dispatch = Delegate.CreateDelegate(create.GetParameters()[0].ParameterType, this, handler);
                callback = create.Invoke(null, new object[] { dispatch });
            }
            catch (Exception) { failed = true; }
        }

        void OnJoin<T>(T message)
        {
            var command = typeof(T).GetField("m_rgchConnect")?.GetValue(message) as string;
            if (command != null) Pending = JoinCode.Invitation(command.Split(' '));
        }

        object Call(string method, params object[] args) => friends.GetMethod(method).Invoke(null, args);

        public List<KeyValuePair<string, object>> Friends()
        {
            var result = new List<KeyValuePair<string, object>>();
            if (!Available) return result;
            try { Enumerate(result); }
            catch (TargetInvocationException) { result.Clear(); }
            return result;
        }

        void Enumerate(List<KeyValuePair<string, object>> result)
        {
            object flags = Enum.Parse(resolve("EFriendFlags"), "k_EFriendFlagImmediate");
            int count = (int)Call("GetFriendCount", flags);
            for (int i = 0; i < count; i++)
            {
                object id = Call("GetFriendByIndex", i, flags);
                if (Convert.ToInt32(Call("GetFriendPersonaState", id)) == 0) continue;
                string name = Protocol.Line((string)Call("GetFriendPersonaName", id));
                result.Add(new KeyValuePair<string, object>(name, id));
            }
        }

        public bool Invite(object friend, string code)
        {
            if (!Available || JoinCode.Parse(code) == null) return false;
            try { return (bool)Call("InviteUserToGame", friend, JoinCode.Switch + " " + code); }
            catch (TargetInvocationException) { return false; }
        }

        public void Dispose()
        {
            if (callback is IDisposable subscription) subscription.Dispose();
            else callback?.GetType().GetMethod("Unregister")?.Invoke(callback, null);
            callback = null;
        }
    }
}
