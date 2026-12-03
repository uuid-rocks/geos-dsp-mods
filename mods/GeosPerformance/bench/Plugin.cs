using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace GeosPerfBench
{
    /// <summary>
    /// Loads a save from an isolated folder, runs scripted camera paths with saving blocked, writes frame-time
    /// reports to <c>BepInEx/GeosPerfBench</c>, and optionally quits. Commands go in <c>command.txt</c> there.
    /// </summary>
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public class Plugin : BaseUnityPlugin
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private ConfigEntry<string> _saveFolder = null!;
        private ConfigEntry<string> _save = null!;
        private ConfigEntry<string> _autoRun = null!;
        private ConfigEntry<float> _settleSeconds = null!;
        private ConfigEntry<bool> _uncapped = null!;

        private Harmony? _harmony;
        private string _dir = "";
        private bool _loadRequested;
        private float _loadedAt = -1;
        private float _nextPoll;
        private float _waitUntil;
        private readonly Queue<string> _queue = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private Run? _run;
        private Profile? _profile;
        private bool _deep;

        private sealed class Run
        {
            public string Name = "";
            public string Path = "";
            public double Started;
            public double Warmup = 5;
            public double Duration = 30;
            public double LastFrame = -1;
            public readonly List<float> Frames = new(8192);
            public readonly List<double[]> Cpu = new();
            public int Gc0;
            public long StartTick;
            public float Yaw, Pitch, Dist;
            public float PathPitch = 0.6f, PathDist = 1f;
            public Quaternion PlanetRot;
            public float PlanetDist;
            public bool PlanetMode;
            public Vector3 PlayerPos;
            public Quaternion PlayerRot;
            public int Unfocused;
            public readonly UnityEngine.Profiling.Recorder Gpu = UnityEngine.Profiling.Recorder.Get("FrameTime.GPU");
            public readonly UnityEngine.Profiling.Recorder MainCpu = UnityEngine.Profiling.Recorder.Get("CPU Main Thread Frame Time");
            public readonly UnityEngine.Profiling.Recorder RenderCpu = UnityEngine.Profiling.Recorder.Get("CPU Render Thread Frame Time");
            public double GpuNs, MainNs, RenderNs;
        }

        /// <summary>GeosPerformance's culling statistics, when that plugin is loaded.</summary>
        private static object? CullingStats => AccessTools.TypeByName("GeosPerformance.FrameCulling") is { } t ? AccessTools.Field(t, "Stats").GetValue(null) : null;

        internal static bool BlockSaves;
        internal static bool Frozen;

        [HarmonyPatch(typeof(GameMain), "FixedUpdate")]
        private static class Freeze
        {
            [HarmonyPrefix]
            private static bool Prefix() => !Frozen;
        }

        private void Awake()
        {
            _saveFolder = Config.Bind("Job", "SaveFolder", "", "Windows path of a folder that replaces the game's save folder for this session.");
            _save = Config.Bind("Job", "Save", "", "Save to load from SaveFolder at the main menu.");
            _autoRun = Config.Bind("Job", "AutoRun", "", "Commands separated by ';' to run after the save loads, e.g. 'bench rts 30;bench planet 30;quit'.");
            _settleSeconds = Config.Bind("Job", "SettleSeconds", 20f, "Seconds to wait after loading before AutoRun starts.");
            _uncapped = Config.Bind("Job", "Uncapped", true, "Turn off VSync and the frame cap during runs.");

            _dir = Path.Combine(Paths.BepInExRootPath, "GeosPerfBench");
            Directory.CreateDirectory(_dir);

            if (_saveFolder.Value.Length > 0)
            {
                var folder = _saveFolder.Value.EndsWith("\\") || _saveFolder.Value.EndsWith("/") ? _saveFolder.Value : _saveFolder.Value + "\\";
                AccessTools.Field(typeof(GameConfig), "gameSavePath").SetValue(null, folder);
                BlockSaves = true;
                Logger.LogInfo($"Save folder: {GameConfig.gameSaveFolder}; saving disabled");
            }

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            _harmony.PatchAll(typeof(SaveBlock));
            _harmony.PatchAll(typeof(Freeze));
            _harmony.PatchAll(typeof(DeepProfile));
            FrameTimer.Install(gameObject);
        }

        [HarmonyPatch(typeof(GameSave), nameof(GameSave.SaveCurrentGame))]
        private static class SaveBlock
        {
            [HarmonyPrefix]
            private static bool Prefix(ref bool __result)
            {
                if (!BlockSaves) return true;
                __result = false;
                return false;
            }
        }

        private void Update()
        {
            if (!_loadRequested && _save.Value.Length > 0 && VFPreload.done && DSPGame.MenuDemoLoaded && UIRoot.instance.uiMainMenu.active)
            {
                _loadRequested = true;
                var desc = GameSave.LoadGameDesc(_save.Value);
                if (desc == null)
                {
                    Logger.LogError($"Cannot read save {_save.Value} in {GameConfig.gameSaveFolder}");
                    return;
                }
                Logger.LogInfo($"Loading {_save.Value}");
                DSPGame.StartGame(_save.Value);
                DSPGame.WillEnableSandboxTools = desc.isSandboxMode;
                DSPGame.LoadWithGoalLevel = desc.goalLevel;
            }
            if (_loadRequested && _loadedAt < 0 && GameMain.isRunning && !GameMain.isLoading && !DSPGame.IsMenuDemo && GameMain.localPlanet != null && GameMain.localPlanet.factoryLoaded)
            {
                _loadedAt = Time.realtimeSinceStartup;
                Logger.LogInfo($"Loaded at {_loadedAt:F1}s");
            }
            if (_loadedAt >= 0 && _autoRun.Value.Length > 0 && Time.realtimeSinceStartup - _loadedAt >= _settleSeconds.Value)
            {
                foreach (var c in _autoRun.Value.Split(';'))
                    if (c.Trim().Length > 0) _queue.Enqueue(c.Trim());
                _autoRun.Value = "";
            }

            if (_run != null)
            {
                if (_uncapped.Value)
                {
                    FPSController.vSync = false;
                    FPSController.targetFPS = 1000f;
                }
                return;
            }
            if (Time.realtimeSinceStartup >= _nextPoll)
            {
                _nextPoll = Time.realtimeSinceStartup + 1f;
                var cmdFile = Path.Combine(_dir, "command.txt");
                if (File.Exists(cmdFile))
                {
                    foreach (var line in File.ReadAllLines(cmdFile))
                        if (line.Trim().Length > 0) _queue.Enqueue(line.Trim());
                    File.Delete(cmdFile);
                }
            }
            if (_queue.Count > 0 && Time.realtimeSinceStartup >= _waitUntil)
            {
                var command = _queue.Dequeue();
                try
                {
                    Execute(command);
                }
                catch (Exception e)
                {
                    // Execute catches its own errors; this catches ones from compiling it.
                    Logger.LogError($"{command}: {e}");
                    File.AppendAllText(Path.Combine(_dir, "errors.txt"), $"{command}: {e}\n");
                }
            }
        }

        private void Execute(string command)
        {
            Logger.LogInfo($"Command: {command}");
            var a = command.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            try
            {
                switch (a[0])
                {
                    case "bench":
                        StartRun(a[1], a.Length > 2 ? double.Parse(a[2], Inv) : 30);
                        if (_run != null && a.Length > 4)
                        {
                            _run.PathPitch = float.Parse(a[3], Inv);
                            _run.PathDist = float.Parse(a[4], Inv);
                        }
                        break;
                    case "freeze":
                        Frozen = bool.Parse(a[1]);
                        break;
                    case "pause":
                        GameMain.Pause();
                        break;
                    case "resume":
                        GameMain.Resume();
                        break;
                    case "wait":
                        _waitUntil = Time.realtimeSinceStartup + float.Parse(a[1], Inv);
                        break;
                    case "quit":
                        GameSave.dontSaveToLastExit = true;
                        Application.Quit();
                        break;
                    case "status":
                        File.WriteAllText(Path.Combine(_dir, "status.txt"), Status());
                        break;
                    case "msaa":
                        QualitySettings.antiAliasing = int.Parse(a[1], Inv);
                        break;
                    case "fx":
                        PostEffectController.masterToggle = bool.Parse(a[1]);
                        break;
                    case "shadow":
                        PostEffectController.shadowMode = int.Parse(a[1], Inv);
                        break;
                    case "fm":
                        SetMember(GameMain.localPlanet.factoryModel, a[1], a[2]);
                        break;
                    case "gpui":
                        SetMember(GameMain.localPlanet.factoryModel.gpuiManager, a[1], a[2]);
                        break;
                    case "static":
                        SetMember(AccessTools.TypeByName(a[1]), a[2], a[3]);
                        break;
                    case "camera":
                        SetMember(GameCamera.main, a[1], a[2]);
                        break;
                    case "config":
                        {
                            var entry = BepInEx.Bootstrap.Chainloader.PluginInfos[a[1]].Instance.Config[a[2], a[3]];
                            entry.BoxedValue = Parse(a[4], entry.SettingType);
                            break;
                        }
                    case "configdump":
                        {
                            var entry = BepInEx.Bootstrap.Chainloader.PluginInfos[a[1]].Instance.Config[a[2], a[3]];
                            File.AppendAllText(Path.Combine(_dir, "config.txt"), $"{a[4]} {a[2]}.{a[3]}={entry.BoxedValue}\n");
                            break;
                        }
                    case "rts":
                        {
                            var poser = GameCamera.instance.rtsPoser;
                            GameCamera.instance.planetMode = false;
                            poser.yaw = poser.yawWanted = float.Parse(a[1], Inv);
                            poser.pitchCoef = poser.pitchCoefWanted = float.Parse(a[2], Inv);
                            poser.distCoef = poser.distCoefWanted = float.Parse(a[3], Inv);
                            break;
                        }
                    case "minimap":
                        UIRoot.instance.uiGame.planetGlobe.minimapControl.cam.enabled = bool.Parse(a[1]);
                        break;
                    case "res":
                        Screen.SetResolution(int.Parse(a[1], Inv), int.Parse(a[2], Inv), Screen.fullScreenMode);
                        break;
                    case "entities":
                        File.WriteAllText(Path.Combine(_dir, a[1] + "-entities.txt"), Entities.Report());
                        break;
                    case "queues":
                        {
                            var sb = new StringBuilder();
                            void M(string what, Material? m) => sb.AppendLine(m == null ? $"{what} null" : $"{what} queue={m.renderQueue} shader={m.shader.name} name={m.name} passes={m.passCount}");
                            var planet = GameMain.localPlanet;
                            M("terrain", planet.terrainMaterial);
                            M("ocean", planet.oceanMaterial);
                            M("atmo", planet.atmosMaterial);
                            M("cargo", Configs.builtin.cargoMat);
                            for (int i = 0; i < Configs.builtin.beltMat.Length; i++) M($"belt{i}", Configs.builtin.beltMat[i]);
                            foreach (var r in planet.factoryModel.gpuiManager.objectRenderers)
                                if (r?.lodBatches != null)
                                    foreach (var b in r.lodBatches)
                                        foreach (var m in b.materials)
                                            M($"model{r.modelId} {r.GetType().Name} lod{b.lod}", m);
                            foreach (var mr in UnityEngine.Object.FindObjectsOfType<Renderer>())
                                if (mr.isVisible) M($"renderer {mr.name} layer={mr.gameObject.layer} {mr.GetType().Name}", mr.sharedMaterial);
                            File.WriteAllText(Path.Combine(_dir, "queues.txt"), sb.ToString());
                            break;
                        }
                    case "rend":
                        {
                            int n = 0;
                            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
                                if (r.name.StartsWith(a[1].Replace('_', ' ')) && r.gameObject.scene.IsValid())
                                {
                                    r.enabled = bool.Parse(a[2]);
                                    n++;
                                }
                            Logger.LogInfo($"rend {a[1]}: {n} renderers");
                            break;
                        }
                    case "time":
                        MethodTimer.Add(_harmony!, a[1], a[2]);
                        break;
                    case "cams":
                        {
                            var sb = new StringBuilder();
                            foreach (var c in Camera.allCameras)
                            {
                                var path = c.name;
                                for (var t = c.transform.parent; t != null; t = t.parent) path = t.name + "/" + path;
                                sb.AppendLine($"{path} enabled={c.enabled} depth={c.depth} rect={c.rect} pixels={c.pixelWidth}x{c.pixelHeight} hdr={c.allowHDR} msaa={c.allowMSAA} dynres={c.allowDynamicResolution} rt={(c.targetTexture ? c.targetTexture.name + " " + c.targetTexture.width + "x" + c.targetTexture.height + " " + c.targetTexture.format : "screen")} mask={c.cullingMask:X} clear={c.clearFlags} depthMode={c.depthTextureMode} buffers={c.commandBufferCount} components={string.Join(",", c.GetComponents<Component>().Select(x => x.GetType().Name))}");
                            }
                            foreach (var cv in UnityEngine.Object.FindObjectsOfType<Canvas>())
                                if (cv.isRootCanvas)
                                    sb.AppendLine($"canvas {cv.name} layer={cv.gameObject.layer} active={cv.isActiveAndEnabled} mode={cv.renderMode} camera={(cv.worldCamera ? cv.worldCamera.name : "-")} order={cv.sortingOrder} scale={cv.scaleFactor} pixelPerfect={cv.pixelPerfect}");
                            sb.AppendLine($"device={SystemInfo.graphicsDeviceType} {SystemInfo.graphicsDeviceVersion} screen={Screen.width}x{Screen.height} mode={Screen.fullScreenMode} msaa={QualitySettings.antiAliasing} uiLayout={UICanvasScalerHandler.uiLayoutHeight}");
                            File.WriteAllText(Path.Combine(_dir, "cams.txt"), sb.ToString());
                            break;
                        }
                    case "options":
                        {
                            var w = UIRoot.instance.optionWindow;
                            if (bool.Parse(a[1])) w._Open();
                            else w._Close();
                            break;
                        }
                    case "optslider":
                        UIRoot.instance.optionWindow.GetComponentsInChildren<UnityEngine.UI.Slider>(true).First(x => x.name == a[1]).value = float.Parse(a[2], Inv);
                        break;
                    case "optrevert":
                        UIRoot.instance.optionWindow.OnRevertButtonClick(int.Parse(a[1], Inv));
                        break;
                    case "optthreads":
                        UIRoot.instance.optionWindow.OnAdvancedSettingClick(0);
                        break;
                    case "optapply":
                        UIRoot.instance.optionWindow.OnApplyClick(0);
                        break;
                    case "optcancel":
                        UIRoot.instance.optionWindow.OnCancelClick(0);
                        break;
                    case "uitree":
                        {
                            var sb = new StringBuilder();
                            void Dump(Transform t, int depth)
                            {
                                var rt = t as RectTransform;
                                var text = t.GetComponent<UnityEngine.UI.Text>();
                                sb.Append(' ', depth * 2).Append(t.name).Append(t.gameObject.activeSelf ? "" : " (off)");
                                if (rt != null) sb.Append($" pos={rt.anchoredPosition} size={rt.sizeDelta} anchors={rt.anchorMin}-{rt.anchorMax}");
                                if (text != null) sb.Append($" text=\"{text.text}\"");
                                sb.Append(" [").Append(string.Join(",", t.GetComponents<Component>().Where(c => c is not Transform).Select(c => c.GetType().Name))).AppendLine("]");
                                foreach (Transform child in t) Dump(child, depth + 1);
                            }
                            var root = a.Length > 1 ? UnityEngine.Object.FindObjectsOfType<Canvas>().First(c => c.name == a[1].Replace('_', ' ')).transform : UIRoot.instance.optionWindow.transform;
                            Dump(root, 0);
                            File.WriteAllText(Path.Combine(_dir, $"uitree-{root.name}.txt"), sb.ToString());
                            break;
                        }
                    case "globals":
                        {
                            var sb = new StringBuilder();
                            foreach (var n in new[] { "unity_ShadowSplitSpheres0", "unity_ShadowSplitSpheres1", "unity_ShadowSplitSpheres2", "unity_ShadowSplitSpheres3", "unity_ShadowSplitSqRadii", "unity_LightShadowBias", "_LightSplitsNear", "_LightSplitsFar", "unity_ShadowFadeCenterAndType", "_LightShadowData" })
                                sb.AppendLine($"{n}={Shader.GetGlobalVector(n).ToString("F3")}");
                            var cam = GameCamera.main;
                            sb.AppendLine($"cam pos={cam.transform.position.ToString("F3")} fwd={cam.transform.forward.ToString("F4")} fov={cam.fieldOfView} aspect={cam.aspect} near={cam.nearClipPlane} far={cam.farClipPlane} shadowDistance={QualitySettings.shadowDistance} split={QualitySettings.shadowCascade4Split.ToString("F4")}");
                            File.AppendAllText(Path.Combine(_dir, "globals.txt"), sb.ToString());
                            break;
                        }
                    case "threads":
                        {
                            var o = DSPGame.globalOption;
                            o.parallelThreadCount = int.Parse(a[1], Inv);
                            DSPGame.globalOption = o;
                            GameMain.logic.threadController.ApplyGameOption(o);
                            break;
                        }
                    case "barrier":
                        {
                            var o = DSPGame.globalOption;
                            o.threadBarrierStrategy = new BarrierWaitingStrategy
                            {
                                frameForceEventWait = a[1] == "1",
                                frameSpinCountThreshold = int.Parse(a[2], Inv),
                                phaseForceEventWait = a[3] == "1",
                                phaseSpinCountThreshold = int.Parse(a[4], Inv),
                            };
                            DSPGame.globalOption = o;
                            GameMain.logic.threadController.ApplyGameOption(o);
                            break;
                        }
                    case "affinity":
                        {
                            var o = DSPGame.globalOption;
                            o.autoThreadStrategy = a[1] == "auto";
                            if (!o.autoThreadStrategy)
                            {
                                var s = o.threadAffinityStrategy;
                                s.mainThreadStrategyHybrid = (ThreadAffinityStrategy.EMainThreadStrategyHybrid)Enum.Parse(typeof(ThreadAffinityStrategy.EMainThreadStrategyHybrid), a[1]);
                                s.workerThreadStrategyHybrid = (ThreadAffinityStrategy.EWorkerThreadStrategyHybrid)Enum.Parse(typeof(ThreadAffinityStrategy.EWorkerThreadStrategyHybrid), a[2]);
                                o.threadAffinityStrategy = s;
                            }
                            DSPGame.globalOption = o;
                            GameMain.logic.threadController.ApplyGameOption(o);
                            break;
                        }
                    case "threadinfo":
                        {
                            var tc = GameMain.logic.threadController;
                            var o = DSPGame.globalOption;
                            var tm = tc.threadManager;
                            File.AppendAllText(Path.Combine(_dir, "threadinfo.txt"), $"option count={o.parallelThreadCount} auto={o.autoThreadStrategy} strategy={o.threadAffinityStrategy} barrier={o.threadBarrierStrategy} wanted={tc.wantedThreadCount} enabled={tm.enabledWorkerThreadCount} max={tc.maxWorkerThreadCount} suggested={tc.suggestedWorkerThreadCount} pcores={tm.cpuTopology.pCoreCount} topo={tm.cpuTopology} mainMask={tm.customMainThreadAffinityMask}\n");
                            break;
                        }
                    case "comp":
                        {
                            var cam = a.Length > 3 ? Camera.allCameras.First(x => x.name == a[3].Replace('_', ' ')) : GameCamera.main;
                            var c = cam.GetComponent(a[1]) as Behaviour;
                            if (c != null) c.enabled = bool.Parse(a[2]);
                            else Logger.LogWarning($"no component {a[1]}");
                            break;
                        }
                    case "entsizes":
                        File.WriteAllText(Path.Combine(_dir, "entsizes.txt"), Entities.Sizes());
                        break;
                    case "entsnap":
                        Entities.Snap(a[1]);
                        break;
                    case "entcompare":
                        File.AppendAllText(Path.Combine(_dir, "entcompare.txt"), Entities.Compare(a[1], a[2]));
                        break;
                    case "camoff":
                        foreach (var c in Camera.allCameras)
                            if (c.name == a[1].Replace('_', ' ')) c.enabled = false;
                        break;
                    case "deep":
                        _deep = bool.Parse(a[1]);
                        break;
                    case "uncap":
                        FPSController.vSync = false;
                        FPSController.targetFPS = 1000f;
                        break;
                    case "prof":
                        _profile = new Profile(Path.Combine(_dir, a[1] + "-prof.txt"), int.Parse(a[2], Inv), a.Length > 3 ? a[3] : "*");
                        break;
                    case "entshadow":
                        Entities.SetShadows(int.Parse(a[1], Inv));
                        break;
                    case "capture":
                        ScreenCapture.CaptureScreenshot(Path.Combine(_dir, a[1] + ".png"));
                        break;
                    default:
                        Logger.LogWarning($"Unknown command {command}");
                        break;
                }
            }
            catch (Exception e)
            {
                Logger.LogError($"{command}: {e}");
                File.AppendAllText(Path.Combine(_dir, "errors.txt"), $"{command}: {e}\n");
            }
        }

        private static object Parse(string value, Type type) => type.IsEnum ? Enum.Parse(type, value) : Convert.ChangeType(value, type, Inv);

        /// <param name="target">An instance, or a <see cref="Type"/> for a static member.</param>
        private static void SetMember(object target, string name, string value)
        {
            var type = target as Type ?? target.GetType();
            var instance = target is Type ? null : target;
            var field = AccessTools.Field(type, name);
            if (field != null)
            {
                field.SetValue(instance, Parse(value, field.FieldType));
                return;
            }
            var prop = AccessTools.Property(type, name) ?? throw new MissingMemberException(type.Name, name);
            prop.SetValue(instance, Parse(value, prop.PropertyType));
        }

        private string Status()
        {
            var o = DSPGame.globalOption;
            var sb = new StringBuilder();
            sb.AppendLine($"device={SystemInfo.graphicsDeviceName} api={SystemInfo.graphicsDeviceType} version={SystemInfo.graphicsDeviceVersion}");
            sb.AppendLine($"gfxJobs={SystemInfo.graphicsMultiThreaded} renderingThreadingMode={SystemInfo.renderingThreadingMode}");
            sb.AppendLine($"screen={Screen.width}x{Screen.height} fullscreen={Screen.fullScreenMode} refresh={Screen.currentResolution.refreshRateRatio.value:F2}");
            sb.AppendLine($"vsync={QualitySettings.vSyncCount} targetFrameRate={Application.targetFrameRate} msaa={QualitySettings.antiAliasing} maxQueuedFrames={QualitySettings.maxQueuedFrames}");
            sb.AppendLine($"option: msaa={o.msaa} shadow={PostEffectController.shadowMode} fxMaster={PostEffectController.masterToggle} bloom={o.bloomLevel} ssao={o.ssao} fxaa={o.fxaa} cloud={o.nephogram}");
            sb.AppendLine($"threads={GameMain.logic?.threadController?.threadManager?.enabledWorkerThreadCount}");
            sb.AppendLine($"planet={GameMain.localPlanet?.displayName} entities={GameMain.localPlanet?.factory?.entityCursor} tick={GameMain.gameTick}");
            foreach (var c in Camera.allCameras)
                sb.AppendLine($"camera={c.name} mask={c.cullingMask:X} depth={c.depth} target={(c.targetTexture ? $"{c.targetTexture.width}x{c.targetTexture.height}" : "screen")} path={c.actualRenderingPath}");
            if (GameCamera.main != null && GameMain.mainPlayer != null)
            {
                var pt = GameMain.mainPlayer.transform;
                sb.AppendLine($"cam pos={GameCamera.main.transform.position} |{GameCamera.main.transform.position.magnitude:F1}| far={GameCamera.main.farClipPlane} player={pt.position} local={pt.localPosition} parent={pt.parent?.name} parentPos={pt.parent?.position} parentRot={pt.parent?.rotation} radius={GameMain.localPlanet?.realRadius}");
            }
            sb.AppendLine($"quality pixelLights={QualitySettings.pixelLightCount} shadowDistance={QualitySettings.shadowDistance} cascades={QualitySettings.shadowCascades} split4={QualitySettings.shadowCascade4Split} projection={QualitySettings.shadowProjection} nearPlaneOffset={QualitySettings.shadowNearPlaneOffset} shadowRes={QualitySettings.shadowResolution} shadows={QualitySettings.shadows} lodBias={QualitySettings.lodBias}");
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
                sb.AppendLine($"light={l.name} type={l.type} mode={l.renderMode} shadows={l.shadows} range={l.range:F0} intensity={l.intensity:F2} enabled={l.isActiveAndEnabled} mask={l.cullingMask:X}");
            var cargo = GameMain.localPlanet?.factory?.cargoContainer;
            if (cargo != null)
            {
                var m = Configs.builtin.cargoMesh;
                var mat = Configs.builtin.cargoMat;
                sb.AppendLine($"cargo1={cargo.cargoPool[1].position} |{cargo.cargoPool[1].position.magnitude:F1}| cargo2={cargo.cargoPool[cargo.cursor/2].position}");
                sb.AppendLine($"cargo cursor={cargo.cursor} count={cargo.cargoCount} mesh={m.name} verts={m.vertexCount} indices={m.GetIndexCount(0)} shader={mat.shader.name} passes={mat.passCount} queue={mat.renderQueue}");
                for (int i = 0; i < mat.passCount; i++) sb.AppendLine($"cargo pass {i}={mat.GetPassName(i)}");
            }
            foreach (var p in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                sb.AppendLine($"plugin={p.Metadata.GUID} {p.Metadata.Version}");
            return sb.ToString();
        }

        private void StartRun(string name, double duration)
        {
            if (GameMain.localPlanet == null || GameCamera.instance == null)
            {
                Logger.LogError("bench needs a loaded planet");
                return;
            }
            var cam = GameCamera.instance;
            _run = new Run
            {
                Name = name,
                Path = name.Split('-')[0],
                Duration = duration,
                Started = _clock.Elapsed.TotalSeconds,
                Gc0 = GC.CollectionCount(0),
                StartTick = GameMain.gameTick,
                Yaw = cam.rtsPoser.yawWanted,
                Pitch = cam.rtsPoser.pitchCoefWanted,
                Dist = cam.rtsPoser.distCoefWanted,
                PlanetRot = cam.planetPoser.rotationWanted,
                PlanetDist = cam.planetPoser.distWanted,
                PlanetMode = cam.planetMode,
                PlayerPos = GameMain.mainPlayer.position,
                PlayerRot = GameMain.mainPlayer.transform.localRotation,
            };
            if (CullingStats is { } stats) AccessTools.Method(stats.GetType(), "Reset").Invoke(stats, null);
            _run.Gpu.enabled = _run.MainCpu.enabled = _run.RenderCpu.enabled = true;
            FrameTimer.Reset();
            DeepProfile.Reset();
            MethodTimer.Reset();
        }

        private void LateUpdate()
        {
            if (_profile != null && _profile.Frame()) _profile = null;
            var run = _run;
            if (run == null) return;
            var cam = GameCamera.instance;
            if (!GameMain.isRunning || GameMain.localPlanet == null || cam == null)
            {
                Finish(run, aborted: true);
                return;
            }
            double now = _clock.Elapsed.TotalSeconds;
            double t = now - run.Started;
            double moving = Math.Max(0, t - run.Warmup);
            switch (run.Path)
            {
                case "rts":
                    cam.planetMode = false;
                    cam.rtsPoser.yaw = cam.rtsPoser.yawWanted = run.Yaw + (float)(moving * 12.0);
                    cam.rtsPoser.pitchCoef = cam.rtsPoser.pitchCoefWanted = run.PathPitch;
                    cam.rtsPoser.distCoef = cam.rtsPoser.distCoefWanted = run.PathDist;
                    break;
                case "planet":
                case "planetnear":
                    {
                        cam.planetMode = true;
                        var pp = cam.planetPoser;
                        float r = GameMain.localPlanet.realRadius;
                        pp.distWanted = run.Path == "planet" ? r * 1.6f : r * 0.6f;
                        // A tilted great circle passes over both poles' latitudes and the equator.
                        var axis = Quaternion.AngleAxis(23f, Vector3.forward) * Vector3.up;
                        pp.rotationWanted = Quaternion.AngleAxis((float)(moving * 12.0), axis) * run.PlanetRot;
                        break;
                    }
                case "flick":
                    {
                        // Alternates half-second holds with half-second 150°/s turns, like flicking the mouse.
                        double turns = Math.Floor(moving) * 75.0 + Math.Max(0, (moving % 1.0) - 0.5) * 150.0;
                        cam.planetMode = false;
                        cam.rtsPoser.yaw = cam.rtsPoser.yawWanted = run.Yaw + (float)turns;
                        cam.rtsPoser.pitchCoef = cam.rtsPoser.pitchCoefWanted = run.PathPitch;
                        cam.rtsPoser.distCoef = cam.rtsPoser.distCoefWanted = run.PathDist;
                        break;
                    }
                case "fly":
                    {
                        // Flies 40 m/s along a great circle 20 m above the ground while the camera turns 12°/s, like flying across the planet while panning.
                        var start = run.PlayerPos.normalized;
                        var axis = Vector3.Cross(start, Vector3.up).normalized;
                        var up = Quaternion.AngleAxis((float)(moving * 40.0 / (GameMain.localPlanet.realRadius + 20f)) * Mathf.Rad2Deg, axis) * start;
                        var player = GameMain.mainPlayer;
                        player.position = up * (GameMain.localPlanet.realRadius + 20f);
                        player.uPosition = GameMain.localPlanet.uPosition + Maths.QRotateLF(GameMain.localPlanet.runtimeRotation, player.position);
                        player.transform.localPosition = player.position;
                        player.transform.localRotation = Quaternion.LookRotation(Vector3.Cross(axis, up), up);
                        cam.planetMode = false;
                        cam.rtsPoser.yaw = cam.rtsPoser.yawWanted = run.Yaw + (float)(moving * 12.0);
                        cam.rtsPoser.pitchCoef = cam.rtsPoser.pitchCoefWanted = run.PathPitch;
                        cam.rtsPoser.distCoef = cam.rtsPoser.distCoefWanted = run.PathDist;
                        break;
                    }
                case "idle":
                    break;
            }
            if (t >= run.Warmup && run.LastFrame >= run.Started + run.Warmup)
            {
                run.Frames.Add((float)((now - run.LastFrame) * 1000.0));
                run.GpuNs += run.Gpu.gpuElapsedNanoseconds;
                run.MainNs += run.MainCpu.elapsedNanoseconds;
                run.RenderNs += run.RenderCpu.elapsedNanoseconds;
                FrameTimer.Active = true;
                DeepProfile.Active = _deep;
                MethodTimer.Active = true;
                MethodTimer.Frame();
                if (!Application.isFocused) run.Unfocused++;
            }
            run.LastFrame = now;
            if (t >= run.Warmup && PerformanceMonitor.timeCostsAve != null && Time.frameCount % 30 == 0)
                run.Cpu.Add((double[])PerformanceMonitor.timeCostsAve.Clone());
            if (t >= run.Warmup + run.Duration) Finish(run, aborted: false);
        }

        private void Finish(Run run, bool aborted)
        {
            _run = null;
            var cam = GameCamera.instance;
            if (cam != null)
            {
                cam.rtsPoser.yaw = cam.rtsPoser.yawWanted = run.Yaw;
                cam.rtsPoser.pitchCoef = cam.rtsPoser.pitchCoefWanted = run.Pitch;
                cam.rtsPoser.distCoef = cam.rtsPoser.distCoefWanted = run.Dist;
                cam.planetPoser.rotationWanted = run.PlanetRot;
                cam.planetPoser.distWanted = run.PlanetDist;
                cam.planetMode = run.PlanetMode;
            }
            if (run.Path == "fly" && GameMain.mainPlayer != null)
            {
                var player = GameMain.mainPlayer;
                Logger.LogInfo($"fly ended at player={player.position} camera={GameCamera.main.transform.position}");
                player.position = run.PlayerPos;
                player.uPosition = GameMain.localPlanet.uPosition + Maths.QRotateLF(GameMain.localPlanet.runtimeRotation, player.position);
                player.transform.localPosition = run.PlayerPos;
                player.transform.localRotation = run.PlayerRot;
            }
            FPSController.vSync = DSPGame.globalOption.vSync;
            FPSController.targetFPS = DSPGame.globalOption.maxFps is >= 20 and <= 1000 ? DSPGame.globalOption.maxFps : 1000;

            var frames = run.Frames;
            var sorted = new List<float>(frames);
            sorted.Sort();
            double total = 0;
            int over17 = 0, over33 = 0;
            foreach (var f in frames)
            {
                total += f;
                if (f > 16.667) over17++;
                if (f > 33.333) over33++;
            }
            var sb = new StringBuilder();
            sb.AppendLine($"run={run.Name} aborted={aborted} frames={frames.Count} seconds={total / 1000:F2} ticks={GameMain.gameTick - run.StartTick} gc0={GC.CollectionCount(0) - run.Gc0} unfocused={run.Unfocused}");
            if (sorted.Count > 0)
            {
                int n1 = Math.Max(1, sorted.Count / 100);
                double worst1 = 0;
                for (int i = sorted.Count - n1; i < sorted.Count; i++) worst1 += sorted[i];
                float P(double q) => sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * q))];
                sb.AppendLine(string.Format(Inv,
                    "fps={0:F1} low1={1:F1} p50={2:F2} p95={3:F2} p99={4:F2} p999={5:F2} max={6:F2} over16.7={7:F2}% over33={8}",
                    frames.Count * 1000.0 / total, n1 * 1000.0 / worst1, P(0.5), P(0.95), P(0.99), P(0.999), sorted[sorted.Count - 1],
                    over17 * 100.0 / frames.Count, over33));
            }
            if (run.Cpu.Count > 0)
            {
                var avg = new double[run.Cpu[0].Length];
                foreach (var c in run.Cpu)
                    for (int i = 0; i < avg.Length; i++) avg[i] += c[i] / run.Cpu.Count;
                sb.Append("cpu_ms");
                for (int i = 1; i < avg.Length && i < (int)ECpuWorkEntry.Max; i++)
                    if (avg[i] * 1000 >= 0.05) sb.Append(' ').Append((ECpuWorkEntry)i).Append('=').Append((avg[i] * 1000).ToString("F2", Inv));
                sb.AppendLine();
            }
            if (CullingStats is { } stats) sb.AppendLine(stats.ToString());
            if (frames.Count > 0)
                sb.AppendLine(string.Format(Inv, "frame_timing gpu_ms={0:F3} main_ms={1:F3} render_ms={2:F3}", run.GpuNs / frames.Count / 1e6, run.MainNs / frames.Count / 1e6, run.RenderNs / frames.Count / 1e6));
            run.Gpu.enabled = run.MainCpu.enabled = run.RenderCpu.enabled = false;
            FrameTimer.Active = false;
            sb.Append(FrameTimer.Report());
            if (DeepProfile.Active) sb.Append(DeepProfile.Report());
            DeepProfile.Active = false;
            MethodTimer.Active = false;
            sb.Append(MethodTimer.Report());
            sb.Append(Status());
            var summary = sb.ToString();
            File.WriteAllText(Path.Combine(_dir, run.Name + "-summary.txt"), summary);
            var csv = new StringBuilder("ms\n");
            foreach (var f in frames) csv.AppendLine(f.ToString("F3", Inv));
            File.WriteAllText(Path.Combine(_dir, run.Name + "-frames.csv"), csv.ToString());
            Logger.LogInfo(summary);
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
            _harmony = null;
        }
    }
}
