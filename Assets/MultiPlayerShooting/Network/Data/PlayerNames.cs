using System.Collections.Generic;

namespace MultiplayerShooting.Network.Data
{
    /// <summary>Display names and teams by player id. Filled by the lobby, survives scene loads.</summary>
    public static class PlayerNames
    {
        private static readonly Dictionary<string, string> names = new();
        private static readonly Dictionary<string, int> teams = new();

        public static void Set(string id, string name)
        {
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name)) names[id] = name;
        }

        public static void SetTeam(string id, int team) => teams[id] = team;

        public static int GetTeam(string id) => id != null && teams.TryGetValue(id, out int t) ? t : 0;

        public static string Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return "Unknown";
            if (names.TryGetValue(id, out string n)) return n;
            return "Player-" + (id.Length > 4 ? id.Substring(0, 4) : id);
        }
    }
}
