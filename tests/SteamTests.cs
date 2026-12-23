using CoopPlay;

internal static class SteamTests
{
    enum Flags { k_EFriendFlagImmediate }
    struct Join { public string m_rgchConnect; }
    sealed class Callback<T>
    {
        public delegate void Dispatch(T value);
        public static Dispatch Handler;
        public static Callback<T> Create(Dispatch handler)
        {
            Handler = handler;
            return new Callback<T>();
        }
        public void Unregister() => Handler = null;
    }

    static class Client
    {
        public static bool Initialized => true;
        public static int GetFriendCount(Flags flags) => 2;
        public static int GetFriendByIndex(int index, Flags flags) => index;
        public static int GetFriendPersonaState(int id) => id;
        public static string GetFriendPersonaName(int id) => "Operator";
        public static bool InviteUserToGame(int id, string command)
        {
            Callback<Join>.Handler(new Join { m_rgchConnect = command });
            return id == 1;
        }
    }

    public static void Run()
    {
        using var absent = new SteamInvites(_ => null);
        absent.Register();
        if (absent.Available || absent.Friends().Count != 0) throw new Exception("Missing Steam dependency.");
        using (var steam = new SteamInvites(name => name switch
        {
            "SteamFriends" or "SteamManager" => typeof(Client),
            "Callback`1" => typeof(Callback<>),
            "GameRichPresenceJoinRequested_t" => typeof(Join),
            "EFriendFlags" => typeof(Flags),
            _ => null
        }))
        {
            steam.Register();
            var friend = steam.Friends().Single();
            string code = JoinCode.Generate();
            if (!steam.Invite(friend.Value, code) || steam.Pending != code) throw new Exception("Invitation callback.");
            Callback<Join>.Handler(new Join { m_rgchConnect = "+coopplay 127.0.0.1" });
            if (steam.Pending != null) throw new Exception("Accepted invalid invitation.");
        }
        if (Callback<Join>.Handler != null) throw new Exception("Callback was not unregistered.");
        Console.WriteLine("Simulated Steam invite, callback cleanup and missing Steam bindings passed.");
    }
}
