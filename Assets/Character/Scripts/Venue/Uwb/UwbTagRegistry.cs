using System;
using System.Collections.Generic;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// uid/deviceName → 稳定的 Venue 玩家 id / 队名。击杀数据接入前用默认血量与队别。
    /// </summary>
    [Serializable]
    public class UwbTagRegistry
    {
        [Serializable]
        public class Binding
        {
            public string uid;
            public int playerId;
            public int team;
            public string displayName;
            /// <summary>true 表示由服务器玩家列表里的 uwbCode 绑定，false 为按出现顺序自动分配。</summary>
            public bool fromServer;
        }

        /// <summary>非空时所有标签都归这一队（场馆队别 1=红）。大逃杀全员混战都在红队，其余模式为 null 按编号奇偶均分。</summary>
        public static int? ForcedTeam;

        public static int TeamOfId(int playerId) => ForcedTeam ?? playerId % 2;

        public List<Binding> bindings = new List<Binding>();
        public int defaultMaxHp = 100;

        readonly Dictionary<string, Binding> _byUid = new Dictionary<string, Binding>(64, StringComparer.OrdinalIgnoreCase);
        int _nextAutoId = 1;

        public void Rebuild()
        {
            _byUid.Clear();
            int maxId = 0;
            for (int i = 0; i < bindings.Count; i++)
            {
                Binding b = bindings[i];
                if (b == null || string.IsNullOrEmpty(b.uid))
                    continue;
                _byUid[b.uid] = b;
                if (b.playerId > maxId)
                    maxId = b.playerId;
            }

            _nextAutoId = Math.Max(1, maxId + 1);
        }

        /// <summary>
        /// 服务器玩家列表里马甲绑定的标签：uwbCode 即标签 uid（忽略大小写），playerId 为服务器玩家 id。
        /// 同一 playerId 之前被别的标签占用（含自动编号）的绑定会被移除，避免两个标签对应同一个人。
        /// </summary>
        public void Bind(string uid, int playerId, int team, string displayName)
        {
            if (string.IsNullOrWhiteSpace(uid) || playerId <= 0)
                return;
            uid = uid.Trim();
            for (int i = bindings.Count - 1; i >= 0; i--)
            {
                Binding other = bindings[i];
                if (other.playerId != playerId || string.Equals(other.uid, uid, StringComparison.OrdinalIgnoreCase))
                    continue;
                _byUid.Remove(other.uid);
                bindings.RemoveAt(i);
            }

            if (!_byUid.TryGetValue(uid, out Binding b))
            {
                b = new Binding { uid = uid };
                bindings.Add(b);
                _byUid[uid] = b;
            }

            b.playerId = playerId;
            b.team = ForcedTeam ?? team;
            b.displayName = string.IsNullOrEmpty(displayName) ? uid : displayName;
            b.fromServer = true;
            if (playerId >= _nextAutoId)
                _nextAutoId = playerId + 1;
        }

        static int MockTagNumber(string uid)
        {
            if (uid.Length == 8 && uid.StartsWith("MOCK", StringComparison.Ordinal)
                && int.TryParse(uid.Substring(4), out int n))
                return n;
            return 0;
        }

        public Binding Resolve(string uid, string deviceName)
        {
            if (string.IsNullOrEmpty(uid))
                uid = deviceName;
            if (string.IsNullOrEmpty(uid))
                return null;

            if (_byUid.TryGetValue(uid, out Binding existing))
                return existing;

            // 也试 deviceName 作 key
            if (!string.IsNullOrEmpty(deviceName) && _byUid.TryGetValue(deviceName, out existing))
                return existing;

            // Mock 标签 MOCK000N 固定对应玩家 N，不跟第一次发包的先后顺序走（比分牌 Mock 要按编号点名）
            int mockNo = MockTagNumber(uid);
            int id = mockNo > 0 ? mockNo : _nextAutoId;
            _nextAutoId = Math.Max(_nextAutoId, id + 1);
            var created = new Binding
            {
                uid = uid,
                playerId = id,
                team = TeamOfId(id),
                displayName = string.IsNullOrEmpty(deviceName) ? uid : deviceName
            };
            bindings.Add(created);
            _byUid[uid] = created;
            return created;
        }
    }
}
