using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
#if VRTASKS_PPV2
using UnityEngine.Rendering.PostProcessing;
#endif

namespace VRTasks.EditorTools
{
    /// <summary>
    /// Menu: VR Tasks / Build ... Scene.
    /// Every scene contains the same lab room with three partitioned desk stations (A | B | C);
    /// only the station of the scene's task holds the apparatus, so each task can be filmed separately.
    /// </summary>
    public static class TaskSceneBuilder
    {
        const string Root = "Assets/VRTasks";
        const string ShaderDir = Root + "/Shaders";
        const string MatDir = Root + "/Materials";
        const string SceneDir = Root + "/Scenes";
        const string PaletteDir = MatDir + "/Palette";

        public const float StationSpacing = 2.4f;
        public const float DeskTop = 0.74f;

        static readonly (string id, string title, Color accent)[] Stations =
        {
            ("A", "Keyed Peg Insertion", new Color(0.20f, 0.50f, 0.95f)),
            ("B", "Pin Removal & Constrained Sliding", new Color(0.95f, 0.55f, 0.15f)),
            ("C", "Manual Threaded Fastening", new Color(0.25f, 0.75f, 0.40f)),
        };

        [MenuItem("VR Tasks/Build Task A Scene (Keyed Peg)")]
        public static void BuildTaskA() => Build<TaskA_PegInsertion>("TaskA_PegInsertion", 0);

        [MenuItem("VR Tasks/Build Task B Scene (Pin + Slider)")]
        public static void BuildTaskB() => Build<TaskB_PinSlider>("TaskB_PinSlider", 1);

        [MenuItem("VR Tasks/Build Task C Scene (Thumb Nut)")]
        public static void BuildTaskC() => Build<TaskC_ThreadedFastening>("TaskC_ThreadedFastening", 2);

        [MenuItem("VR Tasks/Convert Imported URP Materials To Standard")]
        public static void ConvertUrpMaterialsMenu()
        {
            int n = UrpMaterialConverter.ConvertAll();
            EditorUtility.DisplayDialog("VR Tasks", $"Converted {n} URP material(s) to Standard.", "OK");
        }

        public static void Build<T>(string sceneName, int stationIndex) where T : TaskBase
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            var surface = AssetDatabase.LoadAssetAtPath<Shader>(ShaderDir + "/HandSurface.shader");
            var outline = AssetDatabase.LoadAssetAtPath<Shader>(ShaderDir + "/Outline.shader");
            var guide = AssetDatabase.LoadAssetAtPath<Shader>(ShaderDir + "/Guide.shader");
            if (!surface || !outline || !guide)
            {
                EditorUtility.DisplayDialog("VR Tasks", "Shaders not found under " + ShaderDir, "OK");
                return;
            }

            UrpMaterialConverter.ConvertAll();
            var objMat = GetOrCreateObjectMaterial();
            var palette = GetOrCreatePalette(objMat);

            string path = SceneDir + "/" + sceneName + ".unity";
            var kept = KeptSettings.Read(path); // video view etc. survive a rebuild

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var env = new GameObject("Environment").transform;
            BuildRoom(env, palette);
            Transform[] desks = new Transform[Stations.Length];
            for (int i = 0; i < Stations.Length; i++)
                desks[i] = BuildStation(env, palette, i, i == stationIndex);
            SetupLighting();

            // Rig
            Vector3 deskOrigin = new Vector3((stationIndex - 1) * StationSpacing, DeskTop, -0.05f);
            var rig = new GameObject("XR Rig");
            rig.transform.position = new Vector3(deskOrigin.x, 0f, deskOrigin.z - 0.48f);
            var offset = new GameObject("Camera Offset");
            offset.transform.SetParent(rig.transform, false);
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(offset.transform, false);
            camGo.transform.localPosition = new Vector3(0f, DeskTop + 0.45f, 0f);
            camGo.transform.localRotation = Quaternion.Euler(25f, 0f, 0f);
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 50f;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.78f, 0.80f, 0.83f);
            camGo.AddComponent<AudioListener>();
            SetupPostProcessing(camGo);

            var tracking = rig.AddComponent<HandTracking>();
            tracking.trackingSpace = rig.transform;
            var boot = rig.AddComponent<RigBootstrap>();
            boot.head = cam;

            var hands = new HandVisual[2];
            for (int i = 0; i < 2; i++)
            {
                var hgo = new GameObject(((HandSide)i) + " Hand");
                hgo.transform.SetParent(rig.transform, false);
                var hv = hgo.AddComponent<HandVisual>();
                hv.side = (HandSide)i;
                hv.surfaceShader = surface;
                hv.outlineShader = outline;
                hv.skinShader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderDir + "/HandSkin.shader");
                hv.skinnedHandPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                    $"Assets/Samples/XR Hands/1.7.3/HandVisualizer/Prefabs/{(i == 0 ? "Left" : "Right")} Hand Tracking.prefab");
                if (!hv.skinnedHandPrefab) Debug.LogWarning("[VRTasks] XR Hands sample hand prefab not found; using the procedural hand.");
                hands[i] = hv;
            }

            // Task
            var taskGo = new GameObject(sceneName);
            taskGo.transform.position = deskOrigin;
            var task = taskGo.AddComponent<T>();
            task.guideShader = guide;
            task.objectMaterial = objMat;
            task.mats = palette;
            task.handVisuals = hands;
            task.rig = rig.transform;
            kept?.Apply(task, boot);

            Directory.CreateDirectory(SceneDir);
            EditorSceneManager.SaveScene(scene, path);
            AddToBuildSettings(path);
            Selection.activeGameObject = taskGo;
            Debug.Log($"[VRTasks] Built {path} (station {Stations[stationIndex].id}).");
        }

        /// <summary>Hand-tuned values read from the previous build of a scene and copied into the rebuilt one.</summary>
        class KeptSettings
        {
            Vector3 m_ViewPos, m_ViewRot;
            bool m_HasTask, m_HasRig;
            bool m_Centered, m_MatchFov;
            float m_Zoom, m_Fov;

            public static KeptSettings Read(string path)
            {
                if (!File.Exists(path)) return null;
                var sc = UnityEngine.SceneManagement.SceneManager.GetSceneByPath(path);
                bool opened = false;
                if (!sc.IsValid() || !sc.isLoaded)
                {
                    sc = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                    opened = true;
                }
                var k = new KeptSettings();
                foreach (var root in sc.GetRootGameObjects())
                {
                    var t = root.GetComponentInChildren<TaskBase>(true);
                    if (t && !k.m_HasTask)
                    {
                        k.m_HasTask = true;
                        k.m_ViewPos = t.videoCamPosition;
                        k.m_ViewRot = t.videoCamRotation;
                    }
                    var r = root.GetComponentInChildren<RigBootstrap>(true);
                    if (r && !k.m_HasRig)
                    {
                        k.m_HasRig = true;
                        k.m_Centered = r.centeredGameView;
                        k.m_MatchFov = r.matchHeadsetFov;
                        k.m_Zoom = r.gameViewZoom;
                        k.m_Fov = r.gameViewFov;
                    }
                }
                if (opened) EditorSceneManager.CloseScene(sc, true);
                return k;
            }

            public void Apply(TaskBase task, RigBootstrap boot)
            {
                if (m_HasTask)
                {
                    task.videoCamPosition = m_ViewPos;
                    task.videoCamRotation = m_ViewRot;
                    Debug.Log($"[VRTasks] Kept video view from the previous build: {m_ViewPos} {m_ViewRot}");
                }
                if (m_HasRig)
                {
                    boot.centeredGameView = m_Centered;
                    boot.matchHeadsetFov = m_MatchFov;
                    boot.gameViewZoom = m_Zoom;
                    boot.gameViewFov = m_Fov;
                }
            }
        }

        // ------------------------------------------------------------------ environment

        static void BuildRoom(Transform env, TaskMaterials p)
        {
            var room = new GameObject("Room").transform;
            room.SetParent(env, false);
            const float W = 9.0f, D = 6.0f, H = 2.9f, zc = 0.6f;
            Box(room, "Floor", new Vector3(0, -0.01f, zc), new Vector3(W, 0.02f, D), 0f, p.floor, 1.2f, true);
            Box(room, "Ceiling", new Vector3(0, H + 0.01f, zc), new Vector3(W, 0.02f, D), 0f, Tint(p.plastic, new Color(0.92f, 0.92f, 0.9f), 0.1f), 2f, false);
            Box(room, "Wall_Back", new Vector3(0, H / 2, zc + D / 2), new Vector3(W, H, 0.1f), 0f, p.wall, 1.5f, false);
            Box(room, "Wall_Front", new Vector3(0, H / 2, zc - D / 2), new Vector3(W, H, 0.1f), 0f, p.wall, 1.5f, false);
            Box(room, "Wall_Left", new Vector3(-W / 2, H / 2, zc), new Vector3(0.1f, H, D), 0f, p.wall, 1.5f, false);
            Box(room, "Wall_Right", new Vector3(W / 2, H / 2, zc), new Vector3(0.1f, H, D), 0f, p.wall, 1.5f, false);

            // Baseboard and ceiling light panels
            var skirting = Tint(p.plastic, new Color(0.25f, 0.25f, 0.27f), 0.3f);
            Box(room, "Skirting_Back", new Vector3(0, 0.05f, zc + D / 2 - 0.06f), new Vector3(W, 0.1f, 0.02f), 0.003f, skirting, 1f, false);
            var panelMat = GetOrCreateEmissive();
            for (int i = -1; i <= 1; i++)
            {
                var lp = Box(room, "LightPanel" + (i + 1), new Vector3(i * StationSpacing, H - 0.01f, 0.1f), new Vector3(1.2f, 0.02f, 0.6f), 0.005f, panelMat, 1f, false);
                lp.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
            }
        }

        static Transform BuildStation(Transform env, TaskMaterials p, int index, bool active)
        {
            var (id, title, accent) = Stations[index];
            var st = new GameObject("Station_" + id).transform;
            st.SetParent(env, false);
            st.localPosition = new Vector3((index - 1) * StationSpacing, 0f, 0f);

            // Desk
            Box(st, "DeskTop", new Vector3(0, DeskTop - 0.015f, 0f), new Vector3(1.4f, 0.03f, 0.8f), 0.006f, p.deskWood, 0.6f, true);
            foreach (var (x, z) in new[] { (-0.66f, -0.36f), (0.66f, -0.36f), (-0.66f, 0.36f), (0.66f, 0.36f) })
                Box(st, "Leg", new Vector3(x, (DeskTop - 0.03f) / 2, z), new Vector3(0.04f, DeskTop - 0.03f, 0.04f), 0.004f, p.darkMetal, 0.3f, true);
            Box(st, "Apron", new Vector3(0, DeskTop - 0.07f, 0.36f), new Vector3(1.28f, 0.08f, 0.02f), 0.003f, p.darkMetal, 0.3f, false);
            Box(st, "Modesty", new Vector3(0, 0.42f, 0.37f), new Vector3(1.28f, 0.36f, 0.015f), 0.003f, p.darkMetal, 0.3f, false);

            // Partitions (fabric panels with aluminium caps)
            const float ph = 1.35f, pz = 0.48f;
            Partition(st, p, "Partition_Back", new Vector3(0, 0, pz), new Vector3(1.72f, ph, 0.05f));
            Partition(st, p, "Partition_Left", new Vector3(-0.86f, 0, -0.08f), new Vector3(0.05f, ph, 1.15f));
            Partition(st, p, "Partition_Right", new Vector3(0.86f, 0, -0.08f), new Vector3(0.05f, ph, 1.15f));

            // Accent stripe and label (helps identify the station when editing video)
            var accentMat = new Material(p.plastic ? p.plastic : new Material(Shader.Find("Standard"))) { color = accent };
            accentMat.SetFloat("_Glossiness", 0.5f);
            accentMat.EnableKeyword("_EMISSION");
            accentMat.SetColor("_EmissionColor", accent * 0.35f);
            accentMat = SaveMat(accentMat, "Accent_" + id);
            Box(st, "AccentStripe", new Vector3(0, ph + 0.012f, pz - 0.028f), new Vector3(1.72f, 0.025f, 0.006f), 0.002f, accentMat, 1f, false);
            // No task title in the scene: the task name is added in video editing.

            // No decorative props on the desk: only the task apparatus.

            // Reflection probe so metals reflect the booth.
            var probeGo = new GameObject("ReflectionProbe");
            probeGo.transform.SetParent(st, false);
            probeGo.transform.localPosition = new Vector3(0, 1.0f, -0.05f);
            var probe = probeGo.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.OnAwake;
            probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.NoTimeSlicing;
            probe.size = new Vector3(1.8f, 2.0f, 1.4f);
            probe.boxProjection = true;
            probe.resolution = 256;
            probe.enabled = active;

            return st;
        }

        static void Partition(Transform st, TaskMaterials p, string name, Vector3 basePos, Vector3 size)
        {
            Box(st, name, basePos + new Vector3(0, size.y / 2 + 0.02f, 0), size, 0.012f, p.fabric, 0.5f, false);
            Vector3 cap = new Vector3(size.x + 0.006f, 0.022f, size.z + 0.006f);
            Box(st, name + "_Cap", basePos + new Vector3(0, size.y + 0.03f, 0), cap, 0.006f, p.brushedSteel, 0.4f, false);
            Box(st, name + "_Foot", basePos + new Vector3(0, 0.012f, 0), cap, 0.004f, p.brushedSteel, 0.4f, false);
        }

        static GameObject Box(Transform parent, string name, Vector3 pos, Vector3 size, float radius, Material mat, float uvTile, bool collider)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var mesh = MeshGen.RoundedBox(size, radius, radius > 0f ? 2 : 1, uvTile);
            mesh.name = name;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            if (collider) go.AddComponent<BoxCollider>().size = size;
            go.isStatic = true;
            return go;
        }

        static void Label(Transform parent, string text, Vector3 pos, float charSize, Color c)
        {
            var go = new GameObject("Label_" + text);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var tm = go.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            tm.font = font;
            go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            tm.text = text;
            tm.fontSize = 96;
            tm.characterSize = charSize;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            tm.color = c;
        }

        static void SetupLighting()
        {
            var light = new GameObject("Key Light").AddComponent<Light>();
            light.type = LightType.Directional;
            // Bright, airy office lighting: strong soft key light, light shadows, high ambient.
            light.intensity = 1.2f;
            light.color = new Color(1f, 0.98f, 0.95f);
            light.shadows = LightShadows.Soft;
            light.shadowStrength = 0.45f;
            light.transform.rotation = Quaternion.Euler(62f, 18f, 0f);

            var fill = new GameObject("Fill Light").AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.intensity = 0.35f;
            fill.color = new Color(0.92f, 0.95f, 1f);
            fill.shadows = LightShadows.None;
            fill.transform.rotation = Quaternion.Euler(35f, 200f, 0f); // from behind the participant

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.86f, 0.87f, 0.90f);
            RenderSettings.ambientEquatorColor = new Color(0.72f, 0.71f, 0.69f);
            RenderSettings.ambientGroundColor = new Color(0.48f, 0.47f, 0.45f);
            RenderSettings.skybox = null;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;

            QualitySettings.antiAliasing = 4;
            QualitySettings.shadowDistance = 6f;
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.shadowResolution = ShadowResolution.High;
        }

        static void SetupPostProcessing(GameObject camGo)
        {
#if VRTASKS_PPV2
            const string layerName = "PostProcessing";
            int layer = EnsureLayer(layerName);
            if (layer < 0) { Debug.LogWarning("[VRTasks] No free layer for post processing."); return; }

            var res = AssetDatabase.LoadAssetAtPath<PostProcessResources>("Packages/com.unity.postprocessing/PostProcessing/PostProcessResources.asset");
            var ppl = camGo.AddComponent<PostProcessLayer>();
            if (res) ppl.Init(res);
            ppl.volumeTrigger = camGo.transform;
            ppl.volumeLayer = 1 << layer;
            ppl.antialiasingMode = PostProcessLayer.Antialiasing.None; // MSAA x4 is used instead (VR friendly)

            string profPath = MatDir + "/VRTasks_PostProfile.asset";
            var profile = AssetDatabase.LoadAssetAtPath<PostProcessProfile>(profPath);
            if (!profile)
            {
                profile = ScriptableObject.CreateInstance<PostProcessProfile>();
                AssetDatabase.CreateAsset(profile, profPath);
            }

            // Values are (re)applied on every build so an existing profile picks up changes.
            // Bright look: neutral tonemapping, higher exposure, light AO, almost no vignette.
            var ao = PPSetting<AmbientOcclusion>(profile);
            ao.mode.Override(AmbientOcclusionMode.MultiScaleVolumetricObscurance);
            ao.intensity.Override(0.3f);
            var cg = PPSetting<ColorGrading>(profile);
            cg.tonemapper.Override(Tonemapper.Neutral);
            cg.postExposure.Override(0.55f);
            cg.saturation.Override(6f);
            cg.contrast.Override(-4f);
            var bloom = PPSetting<Bloom>(profile);
            bloom.intensity.Override(0.5f);
            bloom.threshold.Override(1.1f);
            var vig = PPSetting<Vignette>(profile);
            vig.intensity.Override(0.06f);
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();

            var volGo = new GameObject("PostProcess Volume") { layer = layer };
            var vol = volGo.AddComponent<PostProcessVolume>();
            vol.isGlobal = true;
            vol.priority = 1f;
            vol.sharedProfile = profile;
#else
            Debug.Log("[VRTasks] Post Processing package not compiled yet; rebuild the scene after it imports.");
#endif
        }

#if VRTASKS_PPV2
        static TS PPSetting<TS>(PostProcessProfile profile) where TS : PostProcessEffectSettings
        {
            if (profile.TryGetSettings(out TS s)) return s;
            s = profile.AddSettings<TS>();
            s.hideFlags = HideFlags.HideInInspector | HideFlags.HideInHierarchy;
            AssetDatabase.AddObjectToAsset(s, profile);
            return s;
        }
#endif

        static int EnsureLayer(string name)
        {
            int existing = LayerMask.NameToLayer(name);
            if (existing >= 0) return existing;
            var tm = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
            var layers = tm.FindProperty("layers");
            for (int i = 8; i < 32; i++)
            {
                var el = layers.GetArrayElementAtIndex(i);
                if (string.IsNullOrEmpty(el.stringValue))
                {
                    el.stringValue = name;
                    tm.ApplyModifiedProperties();
                    return i;
                }
            }
            return -1;
        }

        // ------------------------------------------------------------------ materials

        static Material GetOrCreateObjectMaterial()
        {
            Directory.CreateDirectory(MatDir);
            string p = MatDir + "/TaskObject.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(p);
            if (m) return m;
            m = new Material(Shader.Find("Standard"));
            m.SetFloat("_Glossiness", 0.35f);
            AssetDatabase.CreateAsset(m, p);
            AssetDatabase.SaveAssets();
            return m;
        }

        static Material GetOrCreateEmissive()
        {
            string path = PaletteDir + "/CeilingLight.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool isNew = !m;
            if (isNew)
            {
                Directory.CreateDirectory(PaletteDir);
                m = new Material(Shader.Find("Standard")) { color = Color.white };
            }
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", new Color(1f, 0.98f, 0.94f) * 2.2f);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            if (isNew) AssetDatabase.CreateAsset(m, path);
            else EditorUtility.SetDirty(m);
            return m;
        }

        static Material Tint(Material baseMat, Color c, float smooth)
        {
            var m = new Material(baseMat ? baseMat : new Material(Shader.Find("Standard"))) { color = c };
            m.SetFloat("_Glossiness", smooth);
            m.SetFloat("_Metallic", 0f);
            return SaveMat(m, "Tint_" + ColorUtility.ToHtmlStringRGB(c) + "_" + Mathf.RoundToInt(smooth * 100));
        }

        static Material SaveMat(Material m, string name)
        {
            Directory.CreateDirectory(PaletteDir);
            string path = PaletteDir + "/" + name + ".mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing) { EditorUtility.CopySerialized(m, existing); return existing; }
            AssetDatabase.CreateAsset(m, path);
            return m;
        }

        static TaskMaterials GetOrCreatePalette(Material plastic)
        {
            string path = MatDir + "/TaskMaterials.asset";
            var pal = AssetDatabase.LoadAssetAtPath<TaskMaterials>(path);
            if (!pal)
            {
                pal = ScriptableObject.CreateInstance<TaskMaterials>();
                AssetDatabase.CreateAsset(pal, path);
            }
            // Fill only empty slots so manual choices in the inspector are kept.
            pal.plastic = pal.plastic ? pal.plastic : plastic;
            pal.brushedSteel = pal.brushedSteel ? pal.brushedSteel : Load<Material>("Assets/YughuesFreeMetalMaterials/Materials/M_YFMeM_18.mat");
            pal.brightSteel = pal.brightSteel ? pal.brightSteel : Load<Material>("Assets/YughuesFreeMetalMaterials/Materials/M_YFMeM_06.mat");
            pal.darkMetal = pal.darkMetal ? pal.darkMetal : Load<Material>("Assets/YughuesFreeMetalMaterials/Materials/M_YFMeM_15.mat");
            const string cc = "Assets/CaptainCatSparrow/PBR_Materials/500_Materials/Materials/";
            pal.deskWood = pal.deskWood ? pal.deskWood : Load<Material>(cc + "Wood/mWood_1.mat");
            pal.boardWood = pal.boardWood ? pal.boardWood : Load<Material>(cc + "Wood/mWood_2.mat");
            pal.fabric = pal.fabric ? pal.fabric : Load<Material>(cc + "Cloth/mCloth_5.mat");
            pal.wall = pal.wall ? pal.wall : Load<Material>(cc + "Walls/mWall_15.mat");
            pal.floor = pal.floor ? pal.floor : Load<Material>(cc + "Floor/mFloor_8.mat");
            pal.mountingScrew = pal.mountingScrew ? pal.mountingScrew :
                Load<GameObject>("Assets/Screw Heads Pack - Free/Builtin RP/Prefabs/Screws/Titanium/Screw_01_Titanium_Medium.prefab");
            if (pal.deskProps == null || pal.deskProps.Length == 0 || pal.deskProps.All(x => !x))
            {
                const string wt = "Assets/Workplace Tools/Prefabs/";
                pal.deskProps = new[] { "Pliers", "Screwdriver_Cross", "Wrench_Combination", "Hammer_01", "Screwdriver_Single", "Wrench_Open" }
                    .Select(n => Load<GameObject>(wt + n + ".prefab")).Where(g => g).ToArray();
            }
            EditorUtility.SetDirty(pal);
            AssetDatabase.SaveAssets();

            var missing = new List<string>();
            if (!pal.brushedSteel) missing.Add("brushedSteel");
            if (!pal.deskWood) missing.Add("deskWood");
            if (!pal.fabric) missing.Add("fabric");
            if (!pal.wall) missing.Add("wall");
            if (!pal.floor) missing.Add("floor");
            if (missing.Count > 0) Debug.LogWarning("[VRTasks] Palette slots not found: " + string.Join(", ", missing) + ". Assign them in " + path);
            return pal;
        }

        static T Load<T>(string p) where T : Object => AssetDatabase.LoadAssetAtPath<T>(p);

        static void AddToBuildSettings(string path)
        {
            var list = EditorBuildSettings.scenes.ToList();
            if (list.Any(s => s.path == path)) return;
            list.Add(new EditorBuildSettingsScene(path, true));
            EditorBuildSettings.scenes = list.ToArray();
        }
    }

    /// <summary>Switches materials that reference the URP Lit shader (pink in Built-in) to Standard.</summary>
    public static class UrpMaterialConverter
    {
        const string UrpLitGuid = "933532a4fcc9baf4fa0491de14d08ed7";

        public static int ConvertAll()
        {
            var standard = Shader.Find("Standard");
            int count = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.StartsWith("Assets/VRTasks")) continue;
                string text;
                try { text = File.ReadAllText(path); } catch { continue; }
                if (!text.Contains(UrpLitGuid)) continue;

                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (!mat) continue;
                var so = new SerializedObject(mat);
                Color baseColor = ReadColor(so, "_BaseColor", Color.white);
                Texture baseMap = ReadTex(so, "_BaseMap");
                Texture normal = ReadTex(so, "_BumpMap");
                Texture metalMap = ReadTex(so, "_MetallicGlossMap");
                Texture occl = ReadTex(so, "_OcclusionMap");
                float smooth = ReadFloat(so, "_Smoothness", 0.5f);
                float metal = ReadFloat(so, "_Metallic", 0f);

                mat.shader = standard;
                mat.color = baseColor;
                if (baseMap) mat.mainTexture = baseMap;
                if (normal) { mat.SetTexture("_BumpMap", normal); mat.EnableKeyword("_NORMALMAP"); }
                if (metalMap) { mat.SetTexture("_MetallicGlossMap", metalMap); mat.EnableKeyword("_METALLICGLOSSMAP"); }
                if (occl) mat.SetTexture("_OcclusionMap", occl);
                mat.SetFloat("_Glossiness", smooth);
                mat.SetFloat("_Metallic", metal);
                EditorUtility.SetDirty(mat);
                count++;
            }
            if (count > 0) AssetDatabase.SaveAssets();
            return count;
        }

        static SerializedProperty Find(SerializedObject so, string arr, string name)
        {
            var a = so.FindProperty("m_SavedProperties." + arr);
            if (a == null) return null;
            for (int i = 0; i < a.arraySize; i++)
            {
                var el = a.GetArrayElementAtIndex(i);
                if (el.FindPropertyRelative("first").stringValue == name) return el.FindPropertyRelative("second");
            }
            return null;
        }

        static Color ReadColor(SerializedObject so, string n, Color d) { var p = Find(so, "m_Colors", n); return p != null ? p.colorValue : d; }
        static float ReadFloat(SerializedObject so, string n, float d) { var p = Find(so, "m_Floats", n); return p != null ? p.floatValue : d; }
        static Texture ReadTex(SerializedObject so, string n)
        {
            var p = Find(so, "m_TexEnvs", n);
            return p != null ? p.FindPropertyRelative("m_Texture").objectReferenceValue as Texture : null;
        }
    }
}
