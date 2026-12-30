// HornetSilksong.cs  -  Hollow Knight 1.5.78.11833, official Modding API
// References: Assembly-CSharp, PlayMaker, UnityEngine.CoreModule, UnityEngine.Physics2DModule
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using Modding;
using UnityEngine;

namespace HornetSilksong
{
    public class Settings
    {
        public int Crest = 0;          // 0 Hunter, 1 Reaper, 2 Wanderer
        public int Tool = 0;           // 0 Tri-Pin, 1 Sting Shard, 2 Pimpillo
        public bool DiveEnabled = true;
    }

    public class HornetSilksong : Mod, ITogglableMod, IGlobalSettings<Settings>
    {
        internal static HornetSilksong Instance;
        internal static Settings Config = new Settings();
        internal static GameObject HornetPrefab;
        private HornetController controller;

        public HornetSilksong() : base("HornetSilksong") { }
        public override string GetVersion() { return "1.0.0"; }
        public void OnLoadGlobal(Settings s) { Config = s ?? new Settings(); }
        public Settings OnSaveGlobal() { return Config; }

        public override List<(string, string)> GetPreloadNames()
        {
            return new List<(string, string)> { ("GG_Hornet_1", "Boss Holder/Hornet Boss 1") };
        }

        public override void Initialize(Dictionary<string, Dictionary<string, GameObject>> preloaded)
        {
            Instance = this;
            Dictionary<string, GameObject> scene;
            GameObject prefab;
            if (preloaded != null && preloaded.TryGetValue("GG_Hornet_1", out scene)
                && scene.TryGetValue("Boss Holder/Hornet Boss 1", out prefab) && prefab != null)
            {
                HornetPrefab = prefab;
                UnityEngine.Object.DontDestroyOnLoad(prefab);
            }

            GameObject go = new GameObject("HornetSilksongController");
            UnityEngine.Object.DontDestroyOnLoad(go);
            controller = go.AddComponent<HornetController>();

            ModHooks.HeroUpdateHook += OnHeroUpdate;
            ModHooks.SoulGainHook += OnSoulGain;
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged += OnSceneChanged;
        }

        public void Unload()
        {
            ModHooks.HeroUpdateHook -= OnHeroUpdate;
            ModHooks.SoulGainHook -= OnSoulGain;
            UnityEngine.SceneManagement.SceneManager.activeSceneChanged -= OnSceneChanged;
            if (controller != null)
            {
                controller.Cleanup();
                UnityEngine.Object.Destroy(controller.gameObject);
                controller = null;
            }
        }

        private void OnHeroUpdate()
        {
            if (controller != null) controller.HeroTick(HeroController.instance);
        }

        private int OnSoulGain(int amount)
        {
            if (Config.Crest == 1) return amount + 6;             // Reaper
            if (Config.Crest == 2) return Mathf.Max(1, amount - 3); // Wanderer
            return amount;
        }

        private void OnSceneChanged(UnityEngine.SceneManagement.Scene from, UnityEngine.SceneManagement.Scene to)
        {
            if (controller != null) controller.OnSceneChanged();
        }
    }

    // ------------------------------------------------------------------ Audio (reflection)
    internal class SilkAudio
    {
        private readonly List<KeyValuePair<string, UnityEngine.Object>> clips = new List<KeyValuePair<string, UnityEngine.Object>>();
        private Type clipType;
        private Type sourceType;
        private Component source;
        private MethodInfo playOneShot;

        public void Init(GameObject host, GameObject prefab)
        {
            clipType = Type.GetType("UnityEngine.AudioClip, UnityEngine.AudioModule");
            sourceType = Type.GetType("UnityEngine.AudioSource, UnityEngine.AudioModule");
            if (clipType == null || sourceType == null) return;
            source = host.AddComponent(sourceType);
            playOneShot = sourceType.GetMethod("PlayOneShot", new Type[] { clipType, typeof(float) });
            if (prefab != null) Harvest(prefab);
        }

        // Route through the game's mixer so the volume sliders apply.
        public void CopyMixer(GameObject hero)
        {
            if (source == null) return;
            Component heroSource = hero.GetComponent(sourceType);
            PropertyInfo p = sourceType.GetProperty("outputAudioMixerGroup");
            if (heroSource != null && p != null) p.SetValue(source, p.GetValue(heroSource, null), null);
        }

        private void Harvest(GameObject prefab)
        {
            foreach (PlayMakerFSM fsm in prefab.GetComponentsInChildren<PlayMakerFSM>(true))
            {
                try
                {
                    fsm.Preprocess();
                    foreach (FsmState state in fsm.FsmStates)
                    {
                        foreach (FsmStateAction action in state.Actions)
                        {
                            if (action == null) continue;
                            foreach (FieldInfo f in action.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                                Collect(state.Name, f.GetValue(action));
                        }
                    }
                }
                catch (Exception e) { HornetSilksong.Instance.LogWarn("Audio harvest: " + e.Message); }
            }
            foreach (KeyValuePair<string, UnityEngine.Object> c in clips)
                HornetSilksong.Instance.LogDebug("Hornet clip: " + c.Key);
        }

        private void Collect(string state, object value)
        {
            if (value == null) return;
            FsmObject wrapped = value as FsmObject;
            if (wrapped != null) value = wrapped.Value;
            UnityEngine.Object obj = value as UnityEngine.Object;
            if (obj != null)
            {
                if (clipType.IsInstanceOfType(obj))
                    clips.Add(new KeyValuePair<string, UnityEngine.Object>((state + "|" + obj.name).ToLowerInvariant(), obj));
                return;
            }
            IEnumerable list = value as IEnumerable;
            if (list != null && !(value is string))
                foreach (object item in list) Collect(state, item);
        }

        public void Play(float volume, params string[] keywords)
        {
            if (source == null || playOneShot == null) return;
            foreach (string key in keywords)
            {
                List<UnityEngine.Object> found = new List<UnityEngine.Object>();
                foreach (KeyValuePair<string, UnityEngine.Object> c in clips)
                    if (c.Value != null && c.Key.Contains(key)) found.Add(c.Value);
                if (found.Count == 0) continue;
                playOneShot.Invoke(source, new object[] { found[UnityEngine.Random.Range(0, found.Count)], volume });
                return;
            }
        }

        public void Voice() { Play(1f, "yell", "shout", "voice", "hornet_"); }
    }

    // ------------------------------------------------------------------ Visual effects
    internal static class Fx
    {
        private static Material material;
        private static Sprite needle;
        private static Sprite ball;

        private static Material Mat
        {
            get
            {
                if (material == null) material = new Material(Shader.Find("Sprites/Default"));
                return material;
            }
        }

        public static LineRenderer Line(string name, Color color, float width, int points)
        {
            GameObject go = new GameObject(name);
            LineRenderer lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = Mat;
            lr.useWorldSpace = true;
            lr.positionCount = points;
            lr.startWidth = width;
            lr.endWidth = width * 0.4f;
            lr.startColor = color;
            lr.endColor = color;
            lr.sortingOrder = 20;
            return lr;
        }

        public static void Thread(Vector3 a, Vector3 b, float width, float life)
        {
            LineRenderer lr = Line("Silk", Color.white, width, 2);
            lr.SetPosition(0, a);
            lr.SetPosition(1, b);
            lr.gameObject.AddComponent<FadeLine>().Life = life;
        }

        public static void Burst(Vector3 center, float radius, int count)
        {
            for (int i = 0; i < count; i++)
            {
                float a = i * Mathf.PI * 2f / count + UnityEngine.Random.Range(-0.2f, 0.2f);
                Vector3 dir = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                Thread(center + dir * radius * 0.2f, center + dir * radius, 0.09f, 0.3f);
            }
        }

        public static Sprite Needle
        {
            get
            {
                if (needle == null) needle = MakeSprite(64, 12, false);
                return needle;
            }
        }

        public static Sprite Ball
        {
            get
            {
                if (ball == null) ball = MakeSprite(32, 32, true);
                return ball;
            }
        }

        private static Sprite MakeSprite(int w, int h, bool round)
        {
            Texture2D t = new Texture2D(w, h, TextureFormat.ARGB32, false);
            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++)
                {
                    float nx = (x + 0.5f) / w * 2f - 1f;
                    float ny = (y + 0.5f) / h * 2f - 1f;
                    bool inside = round ? nx * nx + ny * ny <= 1f : Mathf.Abs(ny) <= 1f - Mathf.Abs(nx);
                    t.SetPixel(x, y, inside ? Color.white : Color.clear);
                }
            }
            t.Apply();
            return Sprite.Create(t, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 48f);
        }
    }

    internal class FadeLine : MonoBehaviour
    {
        public float Life = 0.2f;
        private float age;
        private LineRenderer line;

        private void Update()
        {
            if (line == null) line = GetComponent<LineRenderer>();
            age += Time.deltaTime;
            Color c = new Color(1f, 1f, 1f, Mathf.Clamp01(1f - age / Life));
            line.startColor = c;
            line.endColor = c;
            if (age >= Life) Destroy(gameObject);
        }
    }

    // ------------------------------------------------------------------ Damage
    internal static class Combat
    {
        private const int EnemyLayer = 11;
        public const int TerrainMask = 1 << 8;

        // Returns true if at least one new target was struck.
        public static bool Strike(Vector2 center, float radius, int damage, AttackTypes type, float direction, HashSet<GameObject> alreadyHit)
        {
            bool any = false;
            foreach (Collider2D col in Physics2D.OverlapCircleAll(center, radius))
            {
                if (col == null) continue;
                HealthManager hm = null;
                if (col.gameObject.layer == EnemyLayer || col.GetComponent<HealthManager>() != null)
                    hm = col.GetComponentInParent<HealthManager>();
                Breakable breakable = col.GetComponent<Breakable>();
                if (hm == null && breakable == null) continue;

                GameObject target = hm != null ? hm.gameObject : breakable.gameObject;
                if (alreadyHit != null && !alreadyHit.Add(target)) continue;

                HitInstance hit = new HitInstance
                {
                    Source = HeroController.instance.gameObject,
                    AttackType = type,
                    DamageDealt = Mathf.Max(1, damage),
                    Direction = direction,
                    Multiplier = 1f,
                    MagnitudeMultiplier = 1f,
                    IgnoreInvulnerable = false
                };
                HitTaker.Hit(hm != null ? hm.gameObject : col.gameObject, hit);
                any = true;
            }
            return any;
        }
    }

    // ------------------------------------------------------------------ Projectiles and tools
    internal enum ShotKind { Spear, Pin, Trap, Bomb }

    internal class Shot : MonoBehaviour
    {
        private ShotKind kind;
        private Vector2 velocity;
        private int damage;
        private float age;
        private Transform owner;
        private LineRenderer tether;
        private SilkAudio audio;
        private readonly HashSet<GameObject> hits = new HashSet<GameObject>();

        public static Shot Spawn(ShotKind kind, Vector3 pos, Vector2 velocity, int damage, Transform owner, SilkAudio audio)
        {
            GameObject go = new GameObject("Hornet" + kind);
            go.transform.position = pos;
            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sortingOrder = 21;
            bool needleLike = kind == ShotKind.Spear || kind == ShotKind.Pin;
            sr.sprite = needleLike ? Fx.Needle : Fx.Ball;
            if (needleLike)
            {
                go.transform.eulerAngles = new Vector3(0f, 0f, Mathf.Atan2(velocity.y, velocity.x) * Mathf.Rad2Deg);
                go.transform.localScale = kind == ShotKind.Spear ? new Vector3(2f, 1.2f, 1f) : new Vector3(0.8f, 0.8f, 1f);
            }
            if (kind == ShotKind.Bomb) sr.color = new Color(0.8f, 0.25f, 0.15f);
            if (kind == ShotKind.Trap) sr.color = new Color(1f, 1f, 1f, 0.75f);

            Shot s = go.AddComponent<Shot>();
            s.kind = kind;
            s.velocity = velocity;
            s.damage = damage;
            s.owner = owner;
            s.audio = audio;
            if (kind == ShotKind.Spear) s.tether = Fx.Line("Tether", Color.white, 0.06f, 2);
            return s;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            age += dt;
            Vector2 pos = transform.position;
            float direction = velocity.x >= 0f ? 0f : 180f;

            if (kind == ShotKind.Trap)
            {
                transform.Rotate(0f, 0f, 120f * dt);
                transform.localScale = Vector3.one * (0.8f + 0.1f * Mathf.Sin(age * 8f));
                if (age > 0.3f && EnemyNear(pos, 0.8f)) Explode(2f);
                else if (age > 10f) Destroy(gameObject);
                return;
            }

            if (kind == ShotKind.Bomb) velocity.y -= 35f * dt;

            Vector2 step = velocity * dt;
            bool wall = Physics2D.Raycast(pos, step.normalized, step.magnitude + 0.1f, Combat.TerrainMask).collider != null;

            if (kind == ShotKind.Bomb)
            {
                if (wall || EnemyNear(pos, 0.5f) || age > 1.8f) { Explode(3f); return; }
                transform.position += (Vector3)step;
                return;
            }

            if (!wall) transform.position += (Vector3)step;
            bool struck = Combat.Strike(transform.position, kind == ShotKind.Spear ? 0.7f : 0.3f, damage,
                kind == ShotKind.Spear ? AttackTypes.Spell : AttackTypes.Generic, direction, hits);

            if (tether != null && owner != null)
            {
                tether.SetPosition(0, owner.position);
                tether.SetPosition(1, transform.position);
            }

            float life = kind == ShotKind.Spear ? 0.38f : 0.7f;
            if (wall || age > life || (struck && kind == ShotKind.Pin)) Destroy(gameObject);
        }

        private static bool EnemyNear(Vector2 pos, float radius)
        {
            foreach (Collider2D col in Physics2D.OverlapCircleAll(pos, radius))
            {
                if (col == null || col.gameObject.layer != 11) continue;
                HealthManager hm = col.GetComponentInParent<HealthManager>();
                if (hm != null && !hm.isDead) return true;
            }
            return false;
        }

        private void Explode(float radius)
        {
            Combat.Strike(transform.position, radius, damage, AttackTypes.Generic, 90f, null);
            Fx.Burst(transform.position, radius, 16);
            if (audio != null) audio.Play(0.8f, "needle", "sphere", "hit");
            Destroy(gameObject);
        }

        private void OnDestroy()
        {
            if (tether != null) Destroy(tether.gameObject);
        }
    }

    // ------------------------------------------------------------------ Main controller
    internal enum Move { None, Dive, Dash, Bind, Spear, Storm }

    internal class HornetController : MonoBehaviour
    {
        private const float TapTime = 0.25f;
        private const float BindHold = 0.3f;
        private static readonly string[] CrestNames = { "Hunter", "Reaper", "Wanderer" };
        private static readonly string[] ToolNames = { "Tri-Pin", "Sting Shard", "Pimpillo" };
        private static readonly int[] ToolMax = { 10, 5, 4 };

        private HeroController hero;
        private Rigidbody2D body;
        private readonly SilkAudio audio = new SilkAudio();
        private readonly int[] ammo = { 10, 5, 4 };

        // visuals
        private GameObject visual;
        private tk2dSpriteAnimator animator;
        private MeshRenderer visualRenderer;
        private tk2dSprite visualSprite;
        private tk2dSprite knightSprite;
        private MeshRenderer knightRenderer;
        private readonly Dictionary<string, tk2dSpriteAnimationClip> anims = new Dictionary<string, tk2dSpriteAnimationClip>();
        private string currentAnim = "";
        private Vector3 lastTrailPos;
        private bool trailing;

        // moves
        private Move move = Move.None;
        private float moveTime;
        private float moveDir;
        private readonly HashSet<GameObject> moveHits = new HashSet<GameObject>();
        private float stormTick;
        private LineRenderer[] storm;
        private float slashAnimTime;
        private float toolAnimTime;
        private float invulnTime;
        private float dashCooldown;
        private bool airDashUsed;

        // input
        private float castStart = -1f;
        private bool castUp;
        private float mapStart = -1f;
        private float superStart = -1f;

        // crest / FSM originals
        private readonly Dictionary<string, float> heroDefaults = new Dictionary<string, float>();
        private readonly Dictionary<Component, Vector3> slashDefaults = new Dictionary<Component, Vector3>();
        private readonly List<KeyValuePair<FsmTransition, FsmState>> fsmDefaults = new List<KeyValuePair<FsmTransition, FsmState>>();
        private bool audioReady;

        // GUI (reflection)
        private bool menuOpen;
        private bool guiSearched;
        private Func<Rect, string, bool> guiButton;
        private Action<Rect, string> guiBox;
        private Action<Rect, string> guiLabel;
        private PropertyInfo guiMatrix;

        // -------------------------------------------------- setup
        private void Attach(HeroController hc)
        {
            hero = hc;
            body = hc.GetComponent<Rigidbody2D>();
            knightSprite = hc.GetComponent<tk2dSprite>();
            knightRenderer = hc.GetComponent<MeshRenderer>();
            move = Move.None;

            if (!audioReady)
            {
                audio.Init(gameObject, HornetSilksong.HornetPrefab);
                audioReady = true;
            }
            audio.CopyMixer(hc.gameObject);

            BuildVisual();
            heroDefaults.Clear();
            slashDefaults.Clear();
            ApplyCrest();
            PatchSpells();
        }

        private void BuildVisual()
        {
            if (visual != null) Destroy(visual);
            anims.Clear();
            currentAnim = "";
            GameObject prefab = HornetSilksong.HornetPrefab;
            if (prefab == null)
            {
                HornetSilksong.Instance.LogError("Hornet prefab missing; keeping Knight sprite.");
                return;
            }
            tk2dSpriteAnimator srcAnim = prefab.GetComponent<tk2dSpriteAnimator>();
            tk2dSprite srcSprite = prefab.GetComponent<tk2dSprite>();
            if (srcAnim == null || srcSprite == null || srcAnim.Library == null) return;

            visual = new GameObject("HornetVisual");
            visual.layer = hero.gameObject.layer;
            visual.transform.SetParent(hero.transform, false);
            visualSprite = visual.AddComponent<tk2dSprite>();
            visualSprite.SetSprite(srcSprite.Collection, srcSprite.spriteId);
            animator = visual.AddComponent<tk2dSpriteAnimator>();
            animator.Library = srcAnim.Library;
            visualRenderer = visual.GetComponent<MeshRenderer>();

            // Line her feet up with the Knight's feet.
            float y = 0f;
            BoxCollider2D knightBox = hero.GetComponent<BoxCollider2D>();
            BoxCollider2D hornetBox = prefab.GetComponent<BoxCollider2D>();
            if (knightBox != null && hornetBox != null)
                y = (knightBox.offset.y - knightBox.size.y / 2f) - (hornetBox.offset.y - hornetBox.size.y / 2f);
            visual.transform.localPosition = new Vector3(0f, y, -0.001f);

            foreach (tk2dSpriteAnimationClip c in srcAnim.Library.clips)
                if (c != null && !string.IsNullOrEmpty(c.name)) HornetSilksong.Instance.LogDebug("Hornet anim: " + c.name);

            Map("idle", "Idle");
            Map("run", "Run");
            Map("jump", "Jump", "Idle");
            Map("fall", "Fall", "Jump");
            Map("gdash", "G Dash", "A Dash");
            Map("adash", "A Dash", "ADash", "G Dash");
            Map("slash", "Counter Attack 2", "CA2", "Counter Attack", "Evade", "G Dash");
            Map("throw", "Throw", "G Throw", "Throw Antic");
            Map("storm", "Sphere Attack", "Sphere Attack G", "Sphere");
            Map("bind", "Sphere Antic A", "Sphere Antic G", "Sphere Antic", "Jump Antic", "Idle");
        }

        private void Map(string key, params string[] names)
        {
            foreach (bool exact in new bool[] { true, false })
            {
                foreach (string name in names)
                {
                    string wanted = name.Replace(" ", "").ToLowerInvariant();
                    foreach (tk2dSpriteAnimationClip c in animator.Library.clips)
                    {
                        if (c == null || c.frames == null || c.frames.Length == 0 || string.IsNullOrEmpty(c.name)) continue;
                        string have = c.name.Replace(" ", "").ToLowerInvariant();
                        if (exact ? have == wanted : have.Contains(wanted))
                        {
                            anims[key] = c;
                            return;
                        }
                    }
                }
            }
        }

        // -------------------------------------------------- crests
        private void SetHeroFloat(string field, float multiplier)
        {
            FieldInfo f = typeof(HeroController).GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f == null || f.FieldType != typeof(float)) return;
            float original;
            if (!heroDefaults.TryGetValue(field, out original))
            {
                original = (float)f.GetValue(hero);
                heroDefaults[field] = original;
            }
            f.SetValue(hero, original * multiplier);
        }

        private void ApplyCrest()
        {
            if (hero == null) return;
            int crest = HornetSilksong.Config.Crest;
            float time = crest == 1 ? 1.35f : (crest == 2 ? 0.65f : 1f);
            float size = crest == 1 ? 1.4f : (crest == 2 ? 0.75f : 1f);

            SetHeroFloat("ATTACK_COOLDOWN_TIME", time);
            SetHeroFloat("ATTACK_COOLDOWN_TIME_CH", time);
            SetHeroFloat("ATTACK_DURATION", time);
            SetHeroFloat("ATTACK_DURATION_CH", time);
            SetHeroFloat("DASH_SPEED", 1.15f);

            FieldInfo scale = typeof(NailSlash).GetField("scale", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (scale == null) return;
            foreach (NailSlash slash in hero.GetComponentsInChildren<NailSlash>(true))
            {
                Vector3 original;
                if (!slashDefaults.TryGetValue(slash, out original))
                {
                    original = (Vector3)scale.GetValue(slash);
                    slashDefaults[slash] = original;
                }
                scale.SetValue(slash, new Vector3(original.x * size, original.y * size, original.z));
            }
        }

        // Redirect vanilla Focus, Vengeful Spirit and Howling Wraiths. Desolate Dive stays for exploration.
        private void PatchSpells()
        {
            fsmDefaults.Clear();
            foreach (PlayMakerFSM fsm in hero.GetComponents<PlayMakerFSM>())
            {
                if (fsm.FsmName != "Spell Control") continue;
                FsmState inactive = fsm.Fsm.GetState("Inactive");
                if (inactive == null) continue;
                foreach (string name in new string[] { "Can Focus?", "Has Fireball?", "Has Scream?" })
                {
                    FsmState state = fsm.Fsm.GetState(name);
                    if (state == null)
                    {
                        HornetSilksong.Instance.LogWarn("Spell state not found: " + name);
                        continue;
                    }
                    foreach (FsmTransition t in state.Transitions)
                    {
                        fsmDefaults.Add(new KeyValuePair<FsmTransition, FsmState>(t, t.ToFsmState));
                        t.ToState = inactive.Name;
                        t.ToFsmState = inactive;
                    }
                }
            }
        }

        // -------------------------------------------------- input (runs inside HeroController.Update)
        private static bool Pressed(InControl.PlayerAction a) { return a != null && a.IsPressed; }

        private static InControl.PlayerAction Optional(object actions, string name)
        {
            FieldInfo f = actions.GetType().GetField(name);
            return f == null ? null : f.GetValue(actions) as InControl.PlayerAction;
        }

        private bool CanAct()
        {
            return hero.acceptingInput && !hero.controlReqlinquished && !Blocked() && !hero.cState.superDashing;
        }

        private bool Blocked()
        {
            return hero.cState.dead || hero.cState.hazardDeath || hero.cState.transitioning
                || hero.cState.recoiling || GameManager.instance.isPaused || PlayerData.instance.atBench;
        }

        public void HeroTick(HeroController hc)
        {
            if (hc == null || InputHandler.Instance == null) return;
            if (hc != hero) Attach(hc);

            PlayerData pd = PlayerData.instance;
            if (pd.atBench)
                for (int i = 0; i < ammo.Length; i++) ammo[i] = ToolMax[i];
            if (hero.cState.onGround || hero.cState.wallSliding) airDashUsed = false;

            var input = InputHandler.Instance.inputActions;
            bool up = input.moveVector.Y > 0.5f || input.up.IsPressed;
            bool down = input.moveVector.Y < -0.5f || input.down.IsPressed;

            HandleTools(input.quickMap, ref mapStart);
            HandleTools(input.superDash, ref superStart);
            if (move != Move.None) return;

            InControl.PlayerAction focus = Optional(input, "focus");
            InControl.PlayerAction quick = Optional(input, "quickCast");
            bool canAct = CanAct();
            bool vanillaDive = down && pd.quakeLevel > 0;

            // Quick Cast: immediate skill
            if (canAct && quick != null && quick.WasPressed && !vanillaDive)
            {
                CastSkill(up);
                return;
            }

            // Cast/Focus: tap = skill, hold = Bind
            bool castPressed = input.cast.WasPressed || (focus != null && focus.WasPressed);
            bool castHeld = input.cast.IsPressed || Pressed(focus);
            if (castPressed && canAct && !vanillaDive)
            {
                castStart = Time.time;
                castUp = up;
            }
            if (castStart >= 0f)
            {
                float held = Time.time - castStart;
                if (!castHeld)
                {
                    castStart = -1f;
                    if (held < TapTime && canAct) CastSkill(castUp || up);
                }
                else if (held >= BindHold && canAct && pd.MPCharge >= Mathf.Max(33, pd.maxMP) && pd.health < pd.maxHealth)
                {
                    castStart = -1f;
                    Begin(Move.Bind);
                    audio.Play(0.9f, "sphere", "thread", "needle");
                    return;
                }
            }

            if (!canAct) return;

            if (input.attack.WasPressed)
            {
                if (HornetSilksong.Config.DiveEnabled && down && !hero.cState.onGround
                    && !hero.cState.wallSliding && !hero.cState.swimming)
                {
                    Begin(Move.Dive);
                    audio.Play(1f, "dash", "needle");
                    audio.Voice();
                    return;
                }
                slashAnimTime = HornetSilksong.Config.Crest == 1 ? 0.35f : (HornetSilksong.Config.Crest == 2 ? 0.16f : 0.25f);
                currentAnim = "";
                if (UnityEngine.Random.value < 0.25f) audio.Voice();
            }

            if (input.dash.WasPressed)
            {
                if (!pd.hasDash && dashCooldown <= 0f && (hero.cState.onGround || !airDashUsed))
                {
                    if (!hero.cState.onGround) airDashUsed = true;
                    Begin(Move.Dash);
                    audio.Play(1f, "dash", "jump");
                }
                else if (pd.hasDash)
                {
                    audio.Play(0.6f, "dash");
                }
            }
        }

        private void HandleTools(InControl.PlayerAction action, ref float start)
        {
            if (action.WasPressed && CanAct()) start = Time.time;
            if (start < 0f || action.IsPressed) return;
            bool tap = Time.time - start < TapTime;
            start = -1f;
            if (tap && move == Move.None && !Blocked()) UseTool();
        }

        private void UseTool()
        {
            int tool = HornetSilksong.Config.Tool;
            if (ammo[tool] <= 0) return;
            ammo[tool]--;

            float dir = hero.cState.facingRight ? 1f : -1f;
            Vector3 pos = hero.transform.position;
            int nail = PlayerData.instance.nailDamage;

            if (tool == 0)
            {
                for (int i = -1; i <= 1; i++)
                {
                    Vector2 v = new Vector2(dir * Mathf.Cos(i * 0.22f), Mathf.Sin(i * 0.22f)) * 32f;
                    Shot.Spawn(ShotKind.Pin, pos, v, Mathf.CeilToInt(nail * 0.6f), hero.transform, audio);
                }
            }
            else if (tool == 1)
            {
                Shot.Spawn(ShotKind.Trap, pos + new Vector3(dir * 1.5f, 0.3f, 0f), Vector2.zero, nail * 2, hero.transform, audio);
            }
            else
            {
                Shot.Spawn(ShotKind.Bomb, pos, new Vector2(dir * 13f, 11f), nail * 3, hero.transform, audio);
            }
            toolAnimTime = 0.25f;
            currentAnim = "";
            audio.Play(0.9f, "throw", "needle");
        }

        private void CastSkill(bool up)
        {
            if (PlayerData.instance.MPCharge < 33) return;
            hero.TakeMP(33);
            Begin(up ? Move.Storm : Move.Spear);
            audio.Voice();

            if (up)
            {
                audio.Play(1f, "sphere", "thread");
                storm = new LineRenderer[4];
                for (int i = 0; i < storm.Length; i++) storm[i] = Fx.Line("Storm", Color.white, 0.08f, 33);
            }
            else
            {
                audio.Play(1f, "throw", "needle");
                Shot.Spawn(ShotKind.Spear, hero.transform.position, new Vector2(moveDir * 38f, 0f),
                    PlayerData.instance.nailDamage * 2, hero.transform, audio);
            }
        }

        // -------------------------------------------------- moves
        private void Begin(Move m)
        {
            move = m;
            moveTime = 0f;
            stormTick = 0f;
            moveHits.Clear();
            currentAnim = "";
            moveDir = hero.cState.facingRight ? 1f : -1f;
            hero.RelinquishControl();
            hero.AffectedByGravity(false);
            body.velocity = Vector2.zero;
        }

        private void End()
        {
            if (move == Move.None) return;
            move = Move.None;
            currentAnim = "";
            DestroyStorm();
            if (hero == null) return;
            hero.AffectedByGravity(true);
            body.velocity = Vector2.zero;
            if (!hero.cState.dead) hero.RegainControl();
        }

        private void DestroyStorm()
        {
            if (storm == null) return;
            foreach (LineRenderer lr in storm)
                if (lr != null) Destroy(lr.gameObject);
            storm = null;
        }

        private void FixedUpdate()
        {
            if (hero == null) return;
            float dt = Time.fixedDeltaTime;
            if (dashCooldown > 0f) dashCooldown -= dt;

            if (invulnTime > 0f)
            {
                invulnTime -= dt;
                if (invulnTime <= 0f && !hero.cState.recoiling) hero.cState.invulnerable = false;
            }

            if (move == Move.None) return;
            if (hero.cState.dead || hero.cState.hazardDeath || hero.cState.transitioning || hero.cState.recoiling)
            {
                End();
                return;
            }

            moveTime += dt;
            Vector2 pos = hero.transform.position;
            int nail = PlayerData.instance.nailDamage;

            switch (move)
            {
                case Move.Dive: TickDive(pos, nail); break;

                case Move.Dash:
                    body.velocity = new Vector2(moveDir * 22f, 0f);
                    if (moveTime >= 0.22f) { dashCooldown = 0.4f; End(); }
                    break;

                case Move.Bind:
                    body.velocity = Vector2.zero;
                    float a = moveTime * 25f;
                    Vector3 c = hero.transform.position;
                    Fx.Thread(c + new Vector3(Mathf.Cos(a), Mathf.Sin(a) * 1.4f, -0.01f),
                        c + new Vector3(Mathf.Cos(a + 2f), Mathf.Sin(a + 2f) * 1.4f, -0.01f), 0.05f, 0.2f);
                    if (moveTime >= 0.65f)
                    {
                        hero.TakeMP(PlayerData.instance.MPCharge);
                        hero.AddHealth(3);
                        Fx.Burst(c, 2.2f, 14);
                        audio.Voice();
                        End();
                    }
                    break;

                case Move.Spear:
                    body.velocity = Vector2.zero;
                    if (moveTime >= 0.3f) End();
                    break;

                case Move.Storm:
                    body.velocity = Vector2.zero;
                    DrawStorm();
                    stormTick -= dt;
                    if (stormTick <= 0f)
                    {
                        stormTick = 0.21f;
                        Combat.Strike(pos, 2.6f, Mathf.CeilToInt(nail * 0.8f), AttackTypes.Spell, 90f, null);
                    }
                    if (moveTime >= 0.7f) End();
                    break;
            }
        }

        private void TickDive(Vector2 pos, int nail)
        {
            body.velocity = new Vector2(moveDir * 22f, -22f);
            Vector2 tip = pos + new Vector2(moveDir * 0.7f, -0.9f);

            bool bounce = Combat.Strike(tip, 0.8f, nail, AttackTypes.Nail, moveDir > 0f ? 0f : 180f, moveHits);
            if (!bounce)
            {
                foreach (Collider2D col in Physics2D.OverlapCircleAll(tip, 0.45f))
                {
                    DamageHero hazard = col.GetComponent<DamageHero>();
                    if (hazard != null && hazard.hazardType >= 2) { bounce = true; break; }
                }
            }

            if (bounce)
            {
                End();
                hero.Bounce();          // also restores air dash and double jump
                airDashUsed = false;
                invulnTime = 0.25f;
                hero.cState.invulnerable = true;
                Fx.Burst(tip, 1.2f, 8);
                audio.Play(0.8f, "hit", "needle");
                return;
            }

            bool wall = Physics2D.Raycast(pos, new Vector2(moveDir, 0f), 0.55f, Combat.TerrainMask).collider != null;
            if (moveTime > 0.04f && (hero.cState.onGround || wall || moveTime > 0.8f)) End();
        }

        private void DrawStorm()
        {
            if (storm == null) return;
            Vector3 c = hero.transform.position;
            for (int i = 0; i < storm.Length; i++)
            {
                if (storm[i] == null) continue;
                float tilt = moveTime * (9f + i * 2f) + i * 0.8f;
                for (int p = 0; p < 33; p++)
                {
                    float a = p / 32f * Mathf.PI * 2f;
                    Vector3 v = new Vector3(Mathf.Cos(a) * 2.5f, Mathf.Sin(a) * (0.5f + i * 0.55f), -0.01f);
                    storm[i].SetPosition(p, c + Quaternion.Euler(0f, 0f, tilt * Mathf.Rad2Deg) * v);
                }
            }
        }

        // -------------------------------------------------- visuals
        private void LateUpdate()
        {
            if (menuOpen) Cursor.visible = true;
            if (hero == null || visual == null || animator == null) return;

            if (knightSprite != null)
            {
                Color k = knightSprite.color;
                if (k.a != 0f) knightSprite.color = new Color(k.r, k.g, k.b, 0f);
            }
            visualRenderer.enabled = knightRenderer == null || knightRenderer.enabled;
            float alpha = hero.cState.invulnerable && Mathf.Repeat(Time.time * 10f, 1f) < 0.5f ? 0.45f : 1f;
            visualSprite.color = new Color(1f, 1f, 1f, alpha);

            if (slashAnimTime > 0f) slashAnimTime -= Time.deltaTime;
            if (toolAnimTime > 0f) toolAnimTime -= Time.deltaTime;

            Vector2 v = body.velocity;
            string key;
            if (move == Move.Dive || move == Move.Dash) key = "adash";
            else if (move == Move.Bind) key = "bind";
            else if (move == Move.Spear) key = "throw";
            else if (move == Move.Storm) key = "storm";
            else if (toolAnimTime > 0f) key = "throw";
            else if (slashAnimTime > 0f) key = "slash";
            else if (hero.cState.dashing) key = hero.cState.onGround ? "gdash" : "adash";
            else if (!hero.cState.onGround) key = v.y > 0.1f ? "jump" : "fall";
            else key = Mathf.Abs(v.x) > 0.5f ? "run" : "idle";

            // The Knight's parent transform handles left/right flipping.
            // If she moonwalks with your sprite set, change 1f to -1f.
            visual.transform.localScale = new Vector3(1f, 1f, 1f);
            visual.transform.localEulerAngles = new Vector3(0f, 0f, move == Move.Dive ? 45f : 0f);

            tk2dSpriteAnimationClip clip;
            if (anims.TryGetValue(key, out clip))
            {
                if (currentAnim != key)
                {
                    currentAnim = key;
                    animator.PlayFromFrame(clip, 0);
                }
                else if (!animator.Playing && (key == "idle" || key == "run"))
                {
                    animator.PlayFromFrame(clip, 0);
                }
            }

            bool trail = move == Move.Dive || move == Move.Dash || hero.cState.dashing;
            Vector3 now = hero.transform.position;
            if (trail && trailing && (now - lastTrailPos).sqrMagnitude < 9f)
            {
                Fx.Thread(lastTrailPos, now, 0.12f, 0.2f);
                Fx.Thread(lastTrailPos + Vector3.up * 0.35f, now + Vector3.up * 0.35f, 0.04f, 0.15f);
            }
            trailing = trail;
            lastTrailPos = now;
        }

        // -------------------------------------------------- menu
        private void FindGui()
        {
            guiSearched = true;
            Type gui = Type.GetType("UnityEngine.GUI, UnityEngine.IMGUIModule");
            if (gui == null) return;
            Type[] args = { typeof(Rect), typeof(string) };
            guiButton = (Func<Rect, string, bool>)Delegate.CreateDelegate(typeof(Func<Rect, string, bool>), gui.GetMethod("Button", args));
            guiBox = (Action<Rect, string>)Delegate.CreateDelegate(typeof(Action<Rect, string>), gui.GetMethod("Box", args));
            guiLabel = (Action<Rect, string>)Delegate.CreateDelegate(typeof(Action<Rect, string>), gui.GetMethod("Label", args));
            guiMatrix = gui.GetProperty("matrix");
        }

        private void OnGUI()
        {
            if (!guiSearched) FindGui();
            if (guiButton == null || hero == null) return;

            float s = Screen.height / 720f;
            object previous = guiMatrix.GetValue(null, null);
            guiMatrix.SetValue(null, Matrix4x4.Scale(new Vector3(s, s, 1f)), null);
            float width = Screen.width / s;
            Settings cfg = HornetSilksong.Config;

            if (guiButton(new Rect(width - 170f, 10f, 160f, 50f),
                (menuOpen ? "Close" : "Crest & Tools") + "\n" + ToolNames[cfg.Tool] + " x" + ammo[cfg.Tool]))
                menuOpen = !menuOpen;

            if (menuOpen)
            {
                float x = width - 350f;
                guiBox(new Rect(x, 68f, 340f, 432f), "Silksong Crest & Tools");
                guiLabel(new Rect(x + 12f, 96f, 300f, 24f), "Crest");
                for (int i = 0; i < 3; i++)
                {
                    if (guiButton(new Rect(x + 10f, 120f + i * 46f, 320f, 42f), (cfg.Crest == i ? "> " : "") + CrestNames[i]))
                    {
                        cfg.Crest = i;
                        ApplyCrest();
                    }
                }
                guiLabel(new Rect(x + 12f, 262f, 300f, 24f), "Tool (tap Map / Super Dash)");
                for (int i = 0; i < 3; i++)
                {
                    if (guiButton(new Rect(x + 10f, 286f + i * 46f, 320f, 42f),
                        (cfg.Tool == i ? "> " : "") + ToolNames[i] + "  " + ammo[i] + "/" + ToolMax[i]))
                        cfg.Tool = i;
                }
                if (guiButton(new Rect(x + 10f, 438f, 320f, 42f), "Diagonal Dive: " + (cfg.DiveEnabled ? "ON" : "OFF (vanilla pogo)")))
                    cfg.DiveEnabled = !cfg.DiveEnabled;
            }
            guiMatrix.SetValue(null, previous, null);
        }

        // -------------------------------------------------- cleanup
        public void OnSceneChanged()
        {
            End();
            castStart = mapStart = superStart = -1f;
            trailing = false;
            foreach (Shot shot in FindObjectsOfType<Shot>()) Destroy(shot.gameObject);
        }

        public void Cleanup()
        {
            OnSceneChanged();
            if (hero != null)
            {
                foreach (KeyValuePair<string, float> pair in heroDefaults)
                {
                    FieldInfo f = typeof(HeroController).GetField(pair.Key, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (f != null) f.SetValue(hero, pair.Value);
                }
                FieldInfo scale = typeof(NailSlash).GetField("scale", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                foreach (KeyValuePair<Component, Vector3> pair in slashDefaults)
                    if (scale != null && pair.Key != null) scale.SetValue(pair.Key, pair.Value);
                if (knightSprite != null) knightSprite.color = Color.white;
                if (invulnTime > 0f) hero.cState.invulnerable = false;
            }
            foreach (KeyValuePair<FsmTransition, FsmState> pair in fsmDefaults)
            {
                if (pair.Value == null) continue;
                pair.Key.ToState = pair.Value.Name;
                pair.Key.ToFsmState = pair.Value;
            }
            if (visual != null) Destroy(visual);
        }
    }
}