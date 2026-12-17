using System.Collections.Generic;
using LetsPiu.Character.Uwb;
using UnityEngine;

namespace LetsPiu.Character
{
    /// <summary>
    /// 按战斗演出提示在角色/大炮挂点播放 VFX_UWB_2.5DView_* 预制体。
    /// 通过 <see cref="UwbCombatFxCatalog"/> 直接引用美术原目录资源，离线包靠引用进包，不复制特效。
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class VenueCombatFxPlayer : MonoBehaviour
    {
        const string HostName = "VenueCombatFxPlayer_Host";
        const string CatalogResourcePath = "UwbCombatFxCatalog";
        const float FxLifetime = 2.5f;
        const float CannonBulletFlightSec = 0.45f;
        const float CannonMuzzleOutwardM = 1.2f;

        public static VenueCombatFxPlayer Current { get; private set; }

        static UwbCombatFxCatalog s_Catalog;
        readonly List<VenuePlayerView> _views = new List<VenuePlayerView>(32);
        readonly Dictionary<int, int> _lastHp = new Dictionary<int, int>(32);
        readonly Dictionary<int, BuffFx> _buffs = new Dictionary<int, BuffFx>(32);
        readonly List<int> _buffScratch = new List<int>(8);

        // 持续型 BUFF 特效：挂在角色身上一直循环，直到死亡或新一局
        sealed class BuffFx
        {
            public bool red;
            public GameObject go;
            public ParticleSystem[] systems;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (Current != null)
                return;
            var host = new GameObject(HostName);
            DontDestroyOnLoad(host);
            host.AddComponent<VenueCombatFxPlayer>();
        }

        void Awake()
        {
            if (Current != null && Current != this)
            {
                Destroy(gameObject);
                return;
            }

            Current = this;
            EnsureCatalog();
            EnsureCannonsIdle();
        }

        static void EnsureCannonsIdle()
        {
            foreach (string name in new[] { "Cannon_Red", "Cannon_Blue" })
            {
                GameObject cannon = GameObject.Find(name);
                Transform skin = cannon != null ? cannon.transform.Find("Cannon_Skin") : null;
                if (skin == null)
                    continue;
                if (skin.GetComponent<VenueCannonAim>() == null)
                    skin.gameObject.AddComponent<VenueCannonAim>();
                else
                {
                    var anim = skin.GetComponent<Animator>();
                    if (anim != null && anim.isActiveAndEnabled)
                        anim.Play("Cannon_Idle", 0, 0f);
                }
            }
        }

        void OnDestroy()
        {
            StopSpawnPreview();
            if (Current == this)
                Current = null;
        }

        public void HandleCue(
            string type,
            int actorId,
            int targetId,
            int venueTeam)
        {
            switch (type)
            {
                case "ShootHit":
                    float hitFlight = PlayShootToward(
                        actorId,
                        targetId,
                        venueTeam == 1
                            ? "Attack/Man/VFX_UWB_2.5DView_Man_Attack_Red"
                            : "Attack/Man/VFX_UWB_2.5DView_Man_Attack_Blue",
                        venueTeam == 1);
                    AfterFlight(hitFlight, () =>
                    {
                        PlayAtPlayer(targetId, "Attack/Man/VFX_UWB_2.5DView_Attack_Behit01");
                        if (targetId > 0 && TryFindView(targetId, out VenuePlayerView hitView))
                            hitView.FlashHit();
                    });
                    break;
                case "ShootKill":
                    float killFlight = PlayShootToward(
                        actorId,
                        targetId,
                        venueTeam == 1
                            ? "Attack/Man/VFX_UWB_2.5DView_Man_Attack_Red"
                            : "Attack/Man/VFX_UWB_2.5DView_Man_Attack_Blue",
                        venueTeam == 1);
                    AfterFlight(killFlight, () =>
                    {
                        PlayAtPlayer(targetId, "Attack/Man/VFX_UWB_2.5DView_Attack_Dead");
                        TryToggleChild(targetId, "VFX_UWB_2.5DView_Attack_Dead", true);
                    });
                    ClearBuff(targetId);
                    break;
                case "TowerHit":
                    // 防御靶灯击中（未必要致死）：对侧大炮转向被击中小人后开火
                    PlayTowerShot(venueTeam, targetId, lethal: false);
                    break;
                case "TowerKill":
                    // venueTeam=受害者队伍：红受害者→蓝炮，蓝受害者→红炮
                    PlayTowerShot(venueTeam, targetId, lethal: true);
                    break;
                case "RangeLightHit":
                    // actorId 是竞速靶短编号：子弹从这盏灯飞向被击中的玩家，到了再播受击
                    AfterFlight(FireFromRangeLight(actorId, targetId), () =>
                    {
                        PlayAtPlayer(targetId, "Attack/Man/VFX_UWB_2.5DView_Attack_Behit01");
                        if (targetId > 0 && TryFindView(targetId, out VenuePlayerView rangeHitView))
                            rangeHitView.FlashHit();
                    });
                    break;
                case "RangeLightKill":
                    AfterFlight(FireFromRangeLight(actorId, targetId), () =>
                    {
                        PlayAtPlayer(targetId, "Attack/Man/VFX_UWB_2.5DView_Attack_Dead");
                        TryToggleChild(targetId, "VFX_UWB_2.5DView_Attack_Dead", true);
                    });
                    ClearBuff(targetId);
                    break;
                case "Revive":
                    // 复活特效只在己方复活区地板上播，同队短时间内多人复活只播一次；玩家脚下什么都不播
                    PlayRebornAtRespawn(actorId, venueTeam);
                    TryToggleChild(actorId, "VFX_UWB_2.5DView_Attack_Dead", false);
                    break;
                case "BuffRed":
                    SetBuff(actorId, true);
                    break;
                case "BuffBlue":
                    SetBuff(actorId, false);
                    break;
                case "Heal":
                    PlayAtPlayer(actorId, "Buff/VFX_UWB_2.5DView_BUFF_Heling");
                    break;
            }
        }

        public void SeedHp(int playerId, int hp)
        {
            _lastHp[playerId] = hp;
        }

        public void NotifyHp(int playerId, int hp)
        {
            // prev > 0：从 0 回升是复活，由 Revive 演出负责，不当作回血
            if (_lastHp.TryGetValue(playerId, out int prev) && prev > 0 && hp > prev)
                HandleCue("Heal", playerId, 0, 0);
            _lastHp[playerId] = hp;
        }

        /// <summary>该玩家当前持有的 BUFF：0 无，1 红，2 蓝。</summary>
        public int BuffOf(int playerId)
        {
            if (!_buffs.TryGetValue(playerId, out BuffFx fx) || fx.go == null)
                return 0;
            return fx.red ? 1 : 2;
        }

        /// <summary>死亡同帧清除；复活不恢复。</summary>
        public void ClearBuff(int playerId)
        {
            if (!_buffs.TryGetValue(playerId, out BuffFx fx))
                return;
            _buffs.Remove(playerId);
            if (fx.go != null)
                Destroy(fx.go);
        }

        public void ClearAllBuffs()
        {
            foreach (BuffFx fx in _buffs.Values)
            {
                if (fx.go != null)
                    Destroy(fx.go);
            }

            _buffs.Clear();
        }

        public void RestoreBuff(int playerId, bool red) => SetBuff(playerId, red);

        void SetBuff(int playerId, bool red)
        {
            if (playerId <= 0 || !TryFindView(playerId, out VenuePlayerView view))
                return;

            // 红蓝互斥：同色重复夺取只保留一份，异色则换掉
            if (_buffs.TryGetValue(playerId, out BuffFx cur) && cur.go != null && cur.red == red)
                return;
            ClearBuff(playerId);

            GameObject prefab = ResolvePrefab(red
                ? "Buff/VFX_UWB_2.5DView_BUFF_Redbuff"
                : "Buff/VFX_UWB_2.5DView_BUFF_Bluebuff");
            if (prefab == null)
                return;

            GameObject go = Instantiate(prefab);
            go.name = prefab.name + "_Loop";
            go.SetActive(true);
            go.transform.SetParent(view.transform, false);
            go.transform.localPosition = Vector3.up * 0.1f;
            go.transform.localRotation = Quaternion.identity;
            _buffs[playerId] = new BuffFx
            {
                red = red,
                go = go,
                systems = go.GetComponentsInChildren<ParticleSystem>(true),
            };
        }

        // 美术预制体的粒子都不循环，播完整套后重新播一遍，直到被清除
        void Update()
        {
            if (_rangeShooter > 0 && Time.time >= _rangeShotAt + RangeShotWaitSec)
                FirePendingRangeShot(null);

            if (_buffs.Count == 0)
                return;

            _buffScratch.Clear();
            foreach (KeyValuePair<int, BuffFx> pair in _buffs)
            {
                BuffFx fx = pair.Value;
                // 角色被销毁（换人数、重建）时特效跟着没了
                if (fx.go == null)
                {
                    _buffScratch.Add(pair.Key);
                    continue;
                }

                bool alive = false;
                for (int i = 0; i < fx.systems.Length && !alive; i++)
                    alive = fx.systems[i].IsAlive(false);
                if (alive)
                    continue;
                for (int i = 0; i < fx.systems.Length; i++)
                    fx.systems[i].Play(false);
            }

            for (int i = 0; i < _buffScratch.Count; i++)
                _buffs.Remove(_buffScratch[i]);
        }

        public void ClearBodyCombatFx(int playerId)
        {
            TryToggleChild(playerId, "VFX_UWB_2.5DView_Attack_Dead", false);
            TryToggleChild(playerId, "VFX_UWB_2.5DView_Attack_Reborn", false);
        }

        System.Collections.IEnumerator DisableChildLater(int playerId, string childName, float delay)
        {
            yield return new WaitForSeconds(delay);
            TryToggleChild(playerId, childName, false);
        }

        // 受击表现等弹道飞到再播
        System.Collections.IEnumerator RunAfter(float delay, System.Action action)
        {
            yield return new WaitForSeconds(delay);
            action();
        }

        void AfterFlight(float flight, System.Action action)
        {
            if (flight <= 0f)
                action();
            else
                StartCoroutine(RunAfter(flight, action));
        }

        // 返回弹道飞行时长，没有弹道时为 0
        float PlayShootToward(int shooterId, int victimId, string attackFxPath, bool red)
        {
            if (shooterId <= 0 || !TryFindView(shooterId, out VenuePlayerView shooter))
                return 0f;

            Vector3 aimPoint = shooter.transform.position + shooter.transform.forward * 8f;
            Quaternion? face = null;
            if (victimId > 0 && TryFindView(victimId, out VenuePlayerView victim))
            {
                aimPoint = victim.transform.position + Vector3.up * 1.2f;
                Vector3 flat = victim.transform.position - shooter.transform.position;
                flat.y = 0f;
                if (flat.sqrMagnitude > 0.0001f)
                {
                    face = Quaternion.LookRotation(flat.normalized, Vector3.up);
                    shooter.AimAt(victim.transform.position);
                }
            }

            return FireFrom(shooter, aimPoint, face, attackFxPath, red);
        }

        float FireFrom(VenuePlayerView shooter, Vector3 aimPoint, Quaternion? face, string attackFxPath, bool red)
        {
            // 枪焰挂在美术挂点 Point003 上；找不到才退回角色根
            Transform muzzleTf = shooter.MuzzleTransform;
            Transform fxParent = muzzleTf != null ? muzzleTf : shooter.transform;
            SpawnFx(attackFxPath, shooter.MuzzleWorldPosition, fxParent, face, atMuzzle: muzzleTf != null);
            shooter.FireToward(aimPoint);

            return VenueBulletTracer.Instance.Fire(shooter.MuzzleWorldPosition, aimPoint, red);
        }

        // 靶灯打玩家的弹道，返回飞行时长；找不到灯或玩家时为 0
        float FireFromRangeLight(int lightShortCode, int victimId)
        {
            VenueTargetLights lights = VenueTargetLights.Current;
            if (lights == null || !lights.TryGetLightPosition(lightShortCode, out Vector3 lightPos)
                || victimId <= 0 || !TryFindView(victimId, out VenuePlayerView victim))
                return 0f;
            return VenueBulletTracer.Instance.Fire(
                lightPos, victim.transform.position + Vector3.up * 1.2f, true);
        }

        // 竞速靶场：RANGE_SHOOT 不带打中哪盏灯，紧跟着的竞速靶熄灭才说明打中了哪盏
        const float RangeShotWaitSec = 0.15f;
        int _rangeShooter;
        bool _rangeShooterRed;
        float _rangeShotAt;

        /// <summary>记下竞速靶场的一次开枪，等熄灭的靶灯来定弹道终点；等不到就朝前打空。</summary>
        public void QueueRangeShot(int shooterId, bool red)
        {
            if (_rangeShooter > 0)
                FirePendingRangeShot(null);
            _rangeShooter = shooterId;
            _rangeShooterRed = red;
            _rangeShotAt = Time.time;
        }

        public int PendingRangeShooter => _rangeShooter;

        /// <summary>竞速靶熄灭：有待定的开枪就打向这盏灯，返回弹道飞行时长；没有待定开枪返回 -1。</summary>
        public float ResolveRangeShot(Vector3 lightWorldPos)
        {
            if (_rangeShooter <= 0)
                return -1f;
            return FirePendingRangeShot(lightWorldPos);
        }

        float FirePendingRangeShot(Vector3? target)
        {
            int shooterId = _rangeShooter;
            _rangeShooter = 0;
            if (!TryFindView(shooterId, out VenuePlayerView shooter))
                return 0f;

            Vector3 aimPoint = shooter.transform.position + shooter.transform.forward * 8f + Vector3.up * 1.2f;
            Quaternion? face = null;
            if (target.HasValue)
            {
                aimPoint = target.Value;
                Vector3 flat = aimPoint - shooter.transform.position;
                flat.y = 0f;
                if (flat.sqrMagnitude > 0.0001f)
                {
                    face = Quaternion.LookRotation(flat.normalized, Vector3.up);
                    shooter.AimAt(aimPoint);
                }
            }

            return FireFrom(
                shooter,
                aimPoint,
                face,
                _rangeShooterRed
                    ? "Attack/Man/VFX_UWB_2.5DView_Man_Attack_Red"
                    : "Attack/Man/VFX_UWB_2.5DView_Man_Attack_Blue",
                _rangeShooterRed);
        }

        /// <summary>最后击杀回顾用：演员不在 VenuePlayerSync 里，直接按 Transform 播枪口特效。</summary>
        public void PlayReplayMuzzle(Transform shooter, int venueTeam, Quaternion face)
        {
            Transform muzzleTf = FindMuzzleOn(shooter);
            Vector3 pos = muzzleTf != null
                ? muzzleTf.position
                : shooter.position + Vector3.up * 1.2f + shooter.forward * 0.4f;
            SpawnFx(
                venueTeam == 1
                    ? "Attack/Man/VFX_UWB_2.5DView_Man_Attack_Red"
                    : "Attack/Man/VFX_UWB_2.5DView_Man_Attack_Blue",
                pos, muzzleTf != null ? muzzleTf : shooter, face, atMuzzle: muzzleTf != null);
        }

        static Transform FindMuzzleOn(Transform root)
        {
            if (root == null)
                return null;
            foreach (Transform c in root.GetComponentsInChildren<Transform>(true))
            {
                if (c.name == "Point003")
                    return c;
            }

            foreach (Transform c in root.GetComponentsInChildren<Transform>(true))
            {
                if (c.name == "gun_point")
                    return c;
            }

            return null;
        }

        /// <summary>最后击杀回顾用：被击杀者的受击与死亡特效。</summary>
        public void PlayReplayKilled(Transform victim)
        {
            SpawnFx("Attack/Man/VFX_UWB_2.5DView_Attack_Behit01", victim.position, victim, null);
            SpawnFx("Attack/Man/VFX_UWB_2.5DView_Attack_Dead", victim.position, victim, null);
            foreach (Transform c in victim.GetComponentsInChildren<Transform>(true))
            {
                if (c.name == "VFX_UWB_2.5DView_Attack_Dead")
                {
                    c.gameObject.SetActive(true);
                    break;
                }
            }
        }

        void PlayAtPlayer(int playerId, string relativePath)
        {
            if (playerId <= 0 || !TryFindView(playerId, out VenuePlayerView view))
                return;
            SpawnFx(relativePath, view.transform.position, view.transform, null);
        }

        [ContextMenu("测试：红队复活区特效")]
        void TestRebornRed() { _rebornLastTime[1] = -100f; HandleCue("Revive", 0, 0, 1); }

        [ContextMenu("测试：蓝队复活区特效")]
        void TestRebornBlue() { _rebornLastTime[0] = -100f; HandleCue("Revive", 0, 0, 0); }

        const float RebornMergeWindowSeconds = 0.5f;

        // 复活区中心相对对应大炮的世界偏移（大炮在地图角落外，复活区在场内）
        [Header("复活区特效（运行时可在 Inspector 里改，点测试菜单立刻看效果）")]
        [Tooltip("红队复活区中心 = 红炮世界位置 + 此偏移（只改 X、Z）")]
        public Vector3 redZoneOffset = new Vector3(-7.4f, 0f, -3f);
        [Tooltip("蓝队复活区中心 = 蓝炮世界位置 + 此偏移（只改 X、Z）")]
        public Vector3 blueZoneOffset = new Vector3(8f, 0f, 5f);
        public float zoneFxScale = 4f;

        readonly float[] _rebornLastTime = { -100f, -100f };
        GameObject _spawnPreview;
        bool _spawnPreviewRed;
        float _spawnPreviewYaw;
        float _spawnPreviewAt = -100f;

        // 复活区平面特效：固定在复活区地板上，不跟随玩家；按复活者离哪个大炮近来选区，同区短时间内只播一次
        void PlayRebornAtRespawn(int actorId, int venueTeam)
        {
            GameObject cannonRed = GameObject.Find("Cannon_Red");
            GameObject cannonBlue = GameObject.Find("Cannon_Blue");
            Transform redSkin = cannonRed != null ? cannonRed.transform.Find("Cannon_Skin") : null;
            Transform blueSkin = cannonBlue != null ? cannonBlue.transform.Find("Cannon_Skin") : null;

            bool isRed = venueTeam != 0;
            if (redSkin != null && blueSkin != null && TryFindView(actorId, out VenuePlayerView view))
            {
                Vector3 p = view.transform.position;
                isRed = (p - redSkin.position).sqrMagnitude <= (p - blueSkin.position).sqrMagnitude;
            }

            int idx = isRed ? 1 : 0;
            if (Time.unscaledTime - _rebornLastTime[idx] < RebornMergeWindowSeconds)
                return;
            _rebornLastTime[idx] = Time.unscaledTime;

            Vector3 world = RespawnWorld(isRed);
            GameObject prefab = ResolvePrefab("Buff/VFX_UWB_2.5DView_BUFF_Heling");
            if (prefab == null)
                return;
            Debug.Log($"[复活区特效] {(isRed ? "红" : "蓝")}队 世界坐标={world} 缩放={zoneFxScale}");
            SpawnRespawnFx(prefab, world, isRed, false);
        }

        /// <summary>已标定就用出生点世界坐标，否则沿用大炮位置加默认偏移。</summary>
        public Vector3 RespawnWorld(bool isRed)
        {
            VenueTargetLightLayout layout = VenueTargetLights.Current != null ? VenueTargetLights.Current.Layout : null;
            Vector3 fallback = DefaultRespawnWorld(isRed);
            if (layout == null || !layout.hasSpawnPoints)
                return fallback;
            return new Vector3(isRed ? layout.redSpawnX : layout.blueSpawnX, fallback.y, isRed ? layout.redSpawnZ : layout.blueSpawnZ);
        }

        /// <summary>复活特效在地平面上的旋转角。未标定出生点时为 0。角度收到 -180～180。</summary>
        public float RespawnYaw(bool isRed)
        {
            VenueTargetLightLayout layout = VenueTargetLights.Current != null ? VenueTargetLights.Current.Layout : null;
            if (layout == null || !layout.hasSpawnPoints)
                return 0f;
            return WrapSpawnYaw(isRed ? layout.redSpawnYaw : layout.blueSpawnYaw);
        }

        /// <summary>把角度收到 -180～180，避免连续微调后数字越积越大。</summary>
        public static float WrapSpawnYaw(float yaw)
        {
            yaw %= 360f;
            if (yaw > 180f)
                yaw -= 360f;
            else if (yaw < -180f)
                yaw += 360f;
            return yaw;
        }

        public Vector3 DefaultRespawnWorld(bool isRed)
        {
            GameObject cannon = GameObject.Find(isRed ? "Cannon_Red" : "Cannon_Blue");
            Transform skin = cannon != null ? cannon.transform.Find("Cannon_Skin") : null;
            Vector3 origin = skin != null ? skin.position : ResolveCannonWorld(isRed ? 1 : 0);
            return origin + (isRed ? redZoneOffset : blueZoneOffset);
        }

        /// <summary>设置页调出生点时循环播放复活特效，挪位置后马上在新位置重播。</summary>
        public void KeepSpawnPreview(bool isRed, Vector3 world)
        {
            Vector3 pos = world + Vector3.up * 0.1f;
            float yaw = RespawnYaw(isRed);
            if (_spawnPreview != null && _spawnPreviewRed == isRed
                && Mathf.Abs(Mathf.DeltaAngle(_spawnPreviewYaw, yaw)) < 0.01f
                && Time.unscaledTime - _spawnPreviewAt < FxLifetime)
            {
                _spawnPreview.transform.position = pos;
                return;
            }

            StopSpawnPreview();
            GameObject prefab = ResolvePrefab("Buff/VFX_UWB_2.5DView_BUFF_Heling");
            if (prefab == null)
                return;
            _spawnPreviewRed = isRed;
            _spawnPreviewYaw = yaw;
            _spawnPreview = SpawnRespawnFx(prefab, world, isRed, true);
            _spawnPreviewAt = Time.unscaledTime;
        }

        public void StopSpawnPreview()
        {
            if (_spawnPreview != null)
                Destroy(_spawnPreview);
            _spawnPreview = null;
            _spawnPreviewAt = -100f;
        }

        GameObject SpawnRespawnFx(GameObject prefab, Vector3 world, bool isRed, bool preview)
        {
            GameObject go = Instantiate(prefab);
            go.name = prefab.name + (preview ? "_RespawnPreview" : "_Respawn");
            float yaw = RespawnYaw(isRed);
            go.transform.SetPositionAndRotation(world + Vector3.up * 0.1f, Quaternion.Euler(0f, yaw, 0f));
            go.transform.localScale = Vector3.one * zoneFxScale;
            go.SetActive(true);
            // 正方形是贴地的水平面片，只转物体朝向时画面不会变，要把角度写进面片粒子。
            ApplyRespawnParticleYaw(go, yaw);
            if (!preview)
                Destroy(go, FxLifetime);
            return go;
        }

        static void ApplyRespawnParticleYaw(GameObject go, float yawDegrees)
        {
            float radians = yawDegrees * Mathf.Deg2Rad;
            ParticleSystem[] systems = go.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                ParticleSystemRenderer renderer = systems[i].GetComponent<ParticleSystemRenderer>();
                if (renderer == null || renderer.renderMode != ParticleSystemRenderMode.HorizontalBillboard)
                    continue;
                ParticleSystem.MainModule main = systems[i].main;
                main.startRotation = main.startRotation.constant + radians;
                systems[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                systems[i].Play(true);
            }
        }

        readonly float[] _cannonLastFire = { -100f, -100f };
        const float CannonFireDedupSec = 0.45f;

        /// <summary>
        /// venueTeam=受害者队伍（0蓝1红）：对侧大炮开火。
        /// 朝向取被击中小人当前世界坐标；短时间内同炮去重（SHOOT+TOWER_KILL 连发）。
        /// </summary>
        void PlayTowerShot(int victimVenueTeam, int victimId, bool lethal)
        {
            bool blueCannon = victimVenueTeam == 1;
            int cannonTeam = blueCannon ? 0 : 1;
            int dedupIdx = blueCannon ? 0 : 1;
            bool fresh = Time.unscaledTime - _cannonLastFire[dedupIdx] >= CannonFireDedupSec;
            if (fresh)
            {
                _cannonLastFire[dedupIdx] = Time.unscaledTime;
                // 短闪 + 炮弹都从真实场景炮口出，不再用 Mock 出生点坐标（会埋在底座/错位）
                FireCannonAt(
                    cannonTeam,
                    victimId,
                    blueCannon
                        ? "Attack/Tower/VFX_UWB_2.5DView_Town_PowerUp_Shot_Blue"
                        : "Attack/Tower/VFX_UWB_2.5DView_Town_PowerUp_Shot_Red",
                    blueCannon
                        ? "Attack/Tower/VFX_UWB_2.5DView_Town_Bullet_Blue"
                        : "Attack/Tower/VFX_UWB_2.5DView_Town_Bullet_Red");
            }

            PlayAtPlayer(victimId,
                blueCannon
                    ? "Attack/Man/VFX_UWB_2.5DView_Attack_Behit02"
                    : "Attack/Man/VFX_UWB_2.5DView_Attack_Behit02_Red");
            if (victimId > 0 && TryFindView(victimId, out VenuePlayerView hitView))
                hitView.FlashHit();

            if (!lethal)
                return;
            PlayAtPlayer(victimId, "Attack/Man/VFX_UWB_2.5DView_Attack_Dead");
            TryToggleChild(victimId, "VFX_UWB_2.5DView_Attack_Dead", true);
            ClearBuff(victimId);
        }

        /// <summary>
        /// venueTeam 0=蓝炮 1=红炮。先转向受害者，转入过半再：炮口短闪 + 炮弹飞向目标。
        /// Town_Bullet 预制体自身不位移（只有缩放/粒子），由代码从炮口 tween 到目标。
        /// </summary>
        void FireCannonAt(int venueTeam, int victimId, string shotFxPath, string bulletFxPath)
        {
            GameObject cannon = GameObject.Find(venueTeam == 0 ? "Cannon_Blue" : "Cannon_Red");
            Transform skin = cannon != null ? cannon.transform.Find("Cannon_Skin") : null;
            if (skin == null)
            {
                Debug.LogWarning($"[VenueCombatFx] 场景里找不到 {(venueTeam == 0 ? "Cannon_Blue" : "Cannon_Red")}/Cannon_Skin，跳过开火特效");
                return;
            }

            VenueCannonAim aim = skin.GetComponent<VenueCannonAim>();
            if (aim == null)
                aim = skin.gameObject.AddComponent<VenueCannonAim>();

            Vector3 target = skin.position + aim.MuzzleForward * 20f;
            if (victimId > 0 && TryFindView(victimId, out VenuePlayerView victim))
                target = victim.transform.position + Vector3.up * 1.2f;

            aim.Fire(target, () =>
            {
                Vector3 muzzle = aim.MuzzleWorldOutward(CannonMuzzleOutwardM);
                Vector3 dir = target - muzzle;
                Quaternion face = dir.sqrMagnitude > 0.01f
                    ? Quaternion.LookRotation(dir.normalized, Vector3.up)
                    : Quaternion.LookRotation(aim.MuzzleForward, Vector3.up);

                // MF06 炮口短闪：贴炮口外、朝目标
                SpawnFx(shotFxPath, muzzle, null, face);
                // 炮弹：从炮口飞向目标（预制体动画不位移，代码补飞行）
                PlayCannonBullet(bulletFxPath, muzzle, target, face);
            });
        }

        void PlayCannonBullet(string relativePath, Vector3 from, Vector3 to, Quaternion face)
        {
            GameObject prefab = ResolvePrefab(relativePath);
            if (prefab == null)
                return;

            GameObject go = Instantiate(prefab);
            go.name = prefab.name + "_Play";
            go.SetActive(true);
            go.transform.position = from;
            go.transform.rotation = face;
            StartCoroutine(FlyCannonBullet(go, from, to, CannonBulletFlightSec));
        }

        System.Collections.IEnumerator FlyCannonBullet(GameObject go, Vector3 from, Vector3 to, float duration)
        {
            float t = 0f;
            float life = Mathf.Max(duration, FxLifetime);
            while (go != null && t < duration)
            {
                t += Time.deltaTime;
                float u = Mathf.Clamp01(t / duration);
                // 轻微抛线，避免贴地穿模
                Vector3 p = Vector3.Lerp(from, to, u);
                p.y += Mathf.Sin(u * Mathf.PI) * 1.5f;
                go.transform.position = p;
                Vector3 d = to - from;
                if (d.sqrMagnitude > 0.01f)
                    go.transform.rotation = Quaternion.LookRotation(d.normalized, Vector3.up);
                yield return null;
            }

            if (go == null)
                yield break;
            if (duration < life)
                yield return new WaitForSeconds(life - duration);
            if (go != null)
                Destroy(go);
        }

        Vector3 ResolveCannonWorld(int venueTeam)
        {
            Vector2 xz = default;
            if (UwbMockBattleHooks.GetCannonVenueXz != null)
            {
                xz = UwbMockBattleHooks.GetCannonVenueXz(venueTeam);
            }
            else
            {
                // 队伍号 0=蓝 1=红；直接取场景里真实大炮的位置
                GameObject cannon = GameObject.Find(venueTeam == 0 ? "Cannon_Blue" : "Cannon_Red");
                Transform skin = cannon != null ? cannon.transform.Find("Cannon_Skin") : null;
                if (skin != null)
                    return skin.position;
                xz = venueTeam == 0 ? new Vector2(-9.4f, -12.1f) : new Vector2(10.5f, 4.6f);
            }

            var sync = VenuePlayerSync.Current;
            Vector3 venue = new Vector3(xz.x, 0f, xz.y);
            if (sync != null && sync.space != null)
                return sync.space.ToWorld(venue);
            return venue;
        }

        void SpawnFx(
            string relativePath,
            Vector3 worldPos,
            Transform parent,
            Quaternion? worldRotation,
            bool atMuzzle = false)
        {
            GameObject prefab = ResolvePrefab(relativePath);
            if (prefab == null)
                return;

            GameObject go = Instantiate(prefab);
            go.name = prefab.name + "_Play";
            go.SetActive(true);
            if (parent != null)
            {
                go.transform.SetParent(parent, false);
                // 挂在 Point003 时贴挂点；挂在角色根时抬高一点避免埋脚底
                go.transform.localPosition = atMuzzle ? Vector3.zero : Vector3.up * 0.1f;
                if (worldRotation.HasValue)
                    go.transform.rotation = worldRotation.Value;
                else
                    go.transform.localRotation = Quaternion.identity;
            }
            else
            {
                go.transform.position = worldPos;
                if (worldRotation.HasValue)
                    go.transform.rotation = worldRotation.Value;
            }

            Destroy(go, FxLifetime);
        }

        void TryToggleChild(int playerId, string childName, bool active)
        {
            if (!TryFindView(playerId, out VenuePlayerView view))
                return;
            Transform t = view.transform.Find(childName);
            if (t == null)
            {
                foreach (Transform c in view.GetComponentsInChildren<Transform>(true))
                {
                    if (c.name == childName)
                    {
                        t = c;
                        break;
                    }
                }
            }

            if (t != null)
                t.gameObject.SetActive(active);
        }

        bool TryFindView(int playerId, out VenuePlayerView view)
        {
            view = null;
            var sync = VenuePlayerSync.Current;
            if (sync == null)
                return false;
            _views.Clear();
            sync.CollectViews(_views);
            for (int i = 0; i < _views.Count; i++)
            {
                if (_views[i] != null && _views[i].Id == playerId)
                {
                    view = _views[i];
                    return true;
                }
            }

            return false;
        }

        static void EnsureCatalog()
        {
            if (s_Catalog != null)
                return;
            s_Catalog = Resources.Load<UwbCombatFxCatalog>(CatalogResourcePath);
            if (s_Catalog == null)
                Debug.LogError(
                    "[VenueCombatFx] 缺少 Resources/" + CatalogResourcePath +
                    ".asset（应引用 GLSA_UWB_2.5DView/Effect 原预制体）");
        }

        static GameObject ResolvePrefab(string relativePath)
        {
            EnsureCatalog();
            GameObject prefab = s_Catalog != null ? s_Catalog.Resolve(relativePath) : null;
            if (prefab == null)
                Debug.LogError("[VenueCombatFx] catalog 未绑定: " + relativePath);
            return prefab;
        }
    }
}
