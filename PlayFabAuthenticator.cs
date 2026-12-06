using easyInputs;
using GorillaLocomotion;
using GorillaNetworking;
using Oculus.Platform;
using Photon.Pun;
using Photon.Realtime;
using PlayFab;
using PlayFab.ClientModels;
using PlayFab.Json;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR;

namespace GorillaNetworking
{
    public class PlayFabAuthenticator : MonoBehaviourPunCallbacks
    {
        public static volatile PlayFabAuthenticator instance;
        public string _playFabPlayerIdCache;
        private string _sessionTicket;
        private string _displayName;
        public string userID;
        private string orgScopedID;
        private string userToken;
        private bool enableCustomAuth = true;
        public GorillaComputer gorillaComputer;
        public Text debugText;
        public bool screenDebugMode;
        public bool loginFailed;
        public string loginDisplayID;
        public GameObject emptyObject;
        private string isup = "true";
        private string localIdPath;
        private string customId;
        private string modFolderName = "Mods";
        public GameObject[] objectsToDisable;
        public GameObject GorillaPlayer;
        public GameObject YourVersion;
        public EasyHand hand;
        public Rigidbody RigidBodyPlayer;
        private PhotonView photonView;
        public List<GameObject> Mods = new List<GameObject>();

        [Header("Staff Tracking")]
        public Text stafflistText;
        public float staffRefreshInterval = 10f;
        public float staffHeartbeatInterval = 20f;
        public float staffOnlineThreshold = 60f;
        private readonly Dictionary<string, string> staff = new Dictionary<string, string>();
        private readonly Dictionary<string, float> lastFetch = new Dictionary<string, float>();
        private readonly Dictionary<string, long> seenCache = new Dictionary<string, long>();
        private readonly Dictionary<string, string> roomCache = new Dictionary<string, string>();
        private bool imStaff = false;
        private bool staffTrackingStarted = false;

        [Header("Staff Session Tracking")]
        public float minSessionSecondsToReport = 15f;   // ignore tiny sessions

        private bool sessionActive = false;
        private long sessionStartUnix;
        private readonly HashSet<string> sessionsInFlight = new HashSet<string>();
        private const string PENDING_SESSIONS_KEY = "UNITY_TAG_PENDING_STAFF_SESSIONS";

        [Serializable] class PendingSession { public string id; public string name; public long start; public long end; }
        [Serializable] class PendingSessionList { public List<PendingSession> items = new List<PendingSession>(); }
        [Serializable] class WebhookMentions { public string[] parse = new string[0]; }
        [Serializable] class WebhookPayload
        {
            public string username = "Staff Tracker";
            public string content;
            public WebhookMentions allowed_mentions = new WebhookMentions();
        }

        // Remote config (fetched from Vercel /api/config)
        [Serializable] class StaffCfg
        {
            public float refreshInterval, heartbeatInterval, onlineThreshold, minSessionSeconds;
        }
        [Serializable] class GameCfg
        {
            public bool ok;
            public string version, expectedSig, titleId, appIdRealtime, appIdVoice;
            public string[] okLibs, okLibPrefixes, canSigs;
            public long minLibSize, maxLibSize;
            public StaffCfg staff;
            public float versionCheckInterval;
        }

        private GameCfg cfg;

        // Reserved names, loaded from Title Data key "ReservedNames" (one PLAYFABID:NAME per line).
        // name (case-insensitive) -> PlayFab ID of the only account allowed to use it
        private readonly Dictionary<string, string> reservedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private const string NO_ROOM = "NOT IN A ROOM";

        // PlayFab IDs allowed to see staff room codes, loaded from Title Data key "StaffRoomViewers".
        private readonly HashSet<string> staffRoomViewers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private bool CanSeeStaffRooms
        {
            get
            {
                return !string.IsNullOrEmpty(_playFabPlayerIdCache) && staffRoomViewers.Contains(_playFabPlayerIdCache);
            }
        }

        private const string VERCEL_BASE = "https://milk-tag-mauve.vercel.app";
        // Obfuscated bootstrap key (XOR + base64). Not a real secret — only slows string dumps.
        private const string _enc_vercelKey = "GAcFHxRfWw=="; // "unity67" XOR "milk"
        private const string _vercelKeyXor = "milk";
        private string _sessionToken = "";
        private long _sessionTokenExp = 0;
        private const string HWID_KEY = "UNITY_TAG_HWID";
        private const string HWID_BAN_KEY = "UNITY_TAG_BANNED_HWID";
        private const string _enc_versionUrl = "HRodBAoMGFocCANXUV4BBhwWDEVSBw0GGg1TWQFAChsUGUIbBx0NVFVHAEEBAh1FUR0YDQcSXF8RHQ8SElxfER0PWwtTUQZBAREYUkRaAwgdFxlBEBwaHRZYGQEWHQ==";
        private const string _key = "unity67";
        private const string PHOTON_SECRET = "h1fCnI8PaD-OidPYangoMLzO6-tyEyGy5pYZntINiy8";

        private string GetVercelKey()
        {
            if (string.IsNullOrEmpty(_enc_vercelKey) || string.IsNullOrEmpty(_vercelKeyXor)) return "";
            try
            {
                byte[] e = Convert.FromBase64String(_enc_vercelKey);
                byte[] k = Encoding.UTF8.GetBytes(_vercelKeyXor);
                byte[] p = new byte[e.Length];
                for (int i = 0; i < e.Length; i++)
                    p[i] = (byte)(e[i] ^ k[i % k.Length]);
                return Encoding.UTF8.GetString(p);
            }
            catch { return ""; }
        }

        // Fallback defaults (overwritten by FetchConfig when available)
        private string CLIENT_VERSION = "live1184";
        private string EXPECTED_SIG = "12604969abc2cd0f92fbdd90bf20d3ab87e97c0ed4cf82424a01b8d633057653";
        private float VersionCheckInterval = 300f;
        private string[] _okLibs = new string[]
        {
            "libil2cpp.so", "liblck_core.so", "liblck_rs.so", "liblck_streaming_rs.so",
            "libmain.so", "libminirtmp.so", "libnative_microphone.so",
            "libngfx_rs.so", "libopenxr_loader.so", "libopus_egpv.so",
            "libovrplatformloader.so", "libunity.so", "libwebrtc-audio.so",
            "lib_burst_generated.so", "libAudioPluginOculusSpatializer.so",
            "libInteractionSdk.so", "libOculusXRPlugin.so", "libOVRLipSync.so",
            "libOVRPlugin.so", "libSDKTelemetry.so", "libfrida_shield.so"
        };
        private string[] _oklibprefixes = new string[]
        {
            "libunity.", "libil2cpp.", "lib_burst_generated."
        };
        private string[] _canSigs = new string[]
        {
            "melonloader", "bepinex", "lemonloader", "inject", "modmenu"
        };
        private long minlibsize = 4096;
        private long maxlibsize = 200L * 1024 * 1024;

        [Range(10f, 120f)]
        public float reportIntervalSeconds = 60f;
        private string _statsUrl = "";
        private string _statsKey = "milk-secret-key-67676767676";
        private int _lastSessions = -1;
        private int _pendingNewJoins;
        private bool _requestInFlight;

        private string canPath;
        private bool isBanned = false;
        public string hardwareId;
        private bool hwidChecked = false;
        private bool versionOk = false;
        private string versionFail = "";
        private string metaUserId = "";
        private string metaNonce = "";
        private string metaAttestation = "";
        private bool metaFinished = false;
        private bool metaLoopStarted = false;
        private bool metaProofStarted = false;
        private bool metaProofDone = false;

        private bool _quitting;

        [Serializable]
        class VLog
        {
            public string type;
            public string title;
            public string message;
            public string customId;
            public string playFabId;
            public string hardwareId;
            public string version;
            public string signature;
            public string deviceModel;
            public string os;
            public string timestamp;
        }

        [Serializable]
        class VAuthReq
        {
            public string version;
            public string customId;
            public string hardwareId;
            public string signature;
            public string deviceModel;
            public string os;
        }

        [Serializable]
        class VAuthResp
        {
            public bool ok;
            public string reason;
            public string expectedVersion;
            public string token;
            public long expiresAt;
            // Nested config object from auth response (same shape as /api/config)
            public GameCfg config;
        }

        public void Awake()
        {
#if !UNITY_EDITOR
            if (UnityEngine.Application.platform != RuntimePlatform.Android)
            {
                UnityEngine.Application.Quit();
                return;
            }
#endif
            StartCoroutine(bih());
            photonView = GetComponent<PhotonView>();
        }

        IEnumerator bih()
        {
            yield return new WaitForSeconds(1f);
            canPath = Path.Combine(UnityEngine.Application.persistentDataPath, "can.txt");

            // Fetch remote config first so TitleId / Photon AppIds / version / sig / libs are not hardcoded
            yield return StartCoroutine(FetchConfig());
            if (cfg == null)
            {
                loginFailed = true;
                if (gorillaComputer != null)
                    gorillaComputer.GeneralFailureMessage("CONFIG FETCH FAILED");
                yield break;
            }

            if (instance == null) instance = this;
            else if (instance != this) { Destroy(gameObject); yield break; }

            localIdPath = Path.Combine(UnityEngine.Application.persistentDataPath, "cd.txt");
            customId = GetOrGenerateCustomId();
            hardwareId = GetHwid();

            if (!metaProofStarted)
            {
                metaProofStarted = true;
                StartCoroutine(FetchMetaProof());
            }

#if !UNITY_EDITOR
            if (!versionOk)
                yield return StartCoroutine(Handshake());

            bool hardVersionFail = !versionOk && versionFail != null &&
                (versionFail.StartsWith("outdated") || versionFail == "rejected");

            if (hardVersionFail)
            {
                loginFailed = true;
                SendV("error", "Auth Failed",
                    "Reason: " + versionFail + "\n" +
                    "Custom ID: " + customId + "\n" +
                    "Hardware ID: " + hardwareId + "\n" +
                    "APK Signature: " + ApkSig() + "\n" +
                    "Device Model: " + SystemInfo.deviceModel + "\n" +
                    "OS: " + SystemInfo.operatingSystem);
                if (gorillaComputer != null)
                    gorillaComputer.GeneralFailureMessage("UPDATE REQUIRED\n" + versionFail);
                yield return new WaitForSeconds(1.5f);
                yield break;
            }
#endif

            AuthenticateWithPlayFab();
            PlayFabSettings.DisableFocusTimeCollection = true;

#if !UNITY_EDITOR
            bool missingMeta = false;
            try
            {
                var t = Type.GetType("GorillaNetworking.MetaAuthenticaticator, Assembly-CSharp");
                if (t != null)
                {
                    var found = UnityEngine.Object.FindObjectsOfType(t);
                    if (found == null || found.Length == 0)
                    {
                        SendV("ban", "Modded Game Detected",
                            "Reason: Missing Meta Auth\n" +
                            "PlayFab ID: " + (_playFabPlayerIdCache ?? "") + "\n" +
                            "Custom ID: " + customId + "\n" +
                            "Hardware ID: " + hardwareId + "\n" +
                            "APK Signature: " + ApkSig() + "\n" +
                            "Device Model: " + SystemInfo.deviceModel + "\n" +
                            "OS: " + SystemInfo.operatingSystem);
                        missingMeta = true;
                    }
                }
            }
            catch { }

            if (missingMeta)
            {
                yield return new WaitForSeconds(2f);
                yield break;
            }

            bool bad = false;

            string sigFail = KeystoreCheck();
            if (sigFail != null)
            {
                SendV("ban", "Modded apk",
                    "Reason: Keystore Mismatch\n" +
                    "PlayFab ID: " + (_playFabPlayerIdCache ?? "") + "\n" +
                    "Custom ID: " + customId + "\n" +
                    "Hardware ID: " + hardwareId + "\n" +
                    "Detail: " + sigFail + "\n" +
                    "APK Signature: " + ApkSig() + "\n" +
                    "Device Model: " + SystemInfo.deviceModel + "\n" +
                    "OS: " + SystemInfo.operatingSystem);
                bad = true;
            }

            string libFail = LibCheck();
            if (libFail != null)
            {
                SendV("ban", "Modded Game Detected",
                    "Reason: Lib Integrity Fail\n" +
                    "PlayFab ID: " + (_playFabPlayerIdCache ?? "") + "\n" +
                    "Custom ID: " + customId + "\n" +
                    "Hardware ID: " + hardwareId + "\n" +
                    "Detail: " + libFail + "\n" +
                    "APK Signature: " + ApkSig() + "\n" +
                    "Device Model: " + SystemInfo.deviceModel + "\n" +
                    "OS: " + SystemInfo.operatingSystem);
                bad = true;
            }

            string canFail = CanCheck();
            if (canFail != "")
            {
                SendV("ban", "Modded Game Detected",
                    "Reason: can.txt Tamper\n" +
                    "PlayFab ID: " + (_playFabPlayerIdCache ?? "") + "\n" +
                    "Custom ID: " + customId + "\n" +
                    "Hardware ID: " + hardwareId + "\n" +
                    "Detail: " + canFail + "\n" +
                    "APK Signature: " + ApkSig() + "\n" +
                    "Device Model: " + SystemInfo.deviceModel + "\n" +
                    "OS: " + SystemInfo.operatingSystem);
                bad = true;
            }

            if (bad)
            {
                yield return new WaitForSeconds(2f);
                BanHardware();
                yield break;
            }
#endif

            string modFolderPath = Path.Combine(UnityEngine.Application.dataPath, modFolderName);
            if (Directory.Exists(modFolderPath))
            {
                foreach (GameObject obj in objectsToDisable)
                    if (obj != null) obj.SetActive(false);
            }
        }

        bool HasValidSessionToken()
        {
            if (string.IsNullOrEmpty(_sessionToken)) return false;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            // refresh a bit early
            return now < (_sessionTokenExp - 30);
        }

        void ApplyConfig(GameCfg c)
        {
            if (c == null || !c.ok) return;
            cfg = c;

            if (!string.IsNullOrEmpty(c.titleId))
                PlayFabSettings.TitleId = c.titleId;
            if (!string.IsNullOrEmpty(c.appIdRealtime))
                PhotonNetwork.PhotonServerSettings.AppSettings.AppIdRealtime = c.appIdRealtime;
            if (!string.IsNullOrEmpty(c.appIdVoice))
                PhotonNetwork.PhotonServerSettings.AppSettings.AppIdVoice = c.appIdVoice;

            if (!string.IsNullOrEmpty(c.version))
                CLIENT_VERSION = c.version;
            if (!string.IsNullOrEmpty(c.expectedSig))
                EXPECTED_SIG = c.expectedSig;

            if (c.okLibs != null && c.okLibs.Length > 0)
                _okLibs = c.okLibs;
            if (c.okLibPrefixes != null && c.okLibPrefixes.Length > 0)
                _oklibprefixes = c.okLibPrefixes;
            if (c.canSigs != null && c.canSigs.Length > 0)
                _canSigs = c.canSigs;

            if (c.minLibSize > 0) minlibsize = c.minLibSize;
            if (c.maxLibSize > 0) maxlibsize = c.maxLibSize;

            if (c.versionCheckInterval > 0f)
                VersionCheckInterval = c.versionCheckInterval;

            if (c.staff != null)
            {
                if (c.staff.refreshInterval > 0f)
                    staffRefreshInterval = c.staff.refreshInterval;
                if (c.staff.heartbeatInterval > 0f)
                    staffHeartbeatInterval = c.staff.heartbeatInterval;
                if (c.staff.onlineThreshold > 0f)
                    staffOnlineThreshold = c.staff.onlineThreshold;
                if (c.staff.minSessionSeconds > 0f)
                    minSessionSecondsToReport = c.staff.minSessionSeconds;
            }

            UnityEngine.Debug.Log("[ApplyConfig] version=" + CLIENT_VERSION + " titleId=" + PlayFabSettings.TitleId);
        }

        void SetAuthHeaders(UnityWebRequest r, bool allowStaticKey)
        {
            if (HasValidSessionToken())
            {
                r.SetRequestHeader("Authorization", "Bearer " + _sessionToken);
            }
            else if (allowStaticKey)
            {
                r.SetRequestHeader("x-key", GetVercelKey());
            }
        }

        IEnumerator FetchConfig()
        {
            using (UnityWebRequest r = UnityWebRequest.Get(VERCEL_BASE + "/api/config"))
            {
                // Prefer session token; fall back to static key for first boot only
                SetAuthHeaders(r, allowStaticKey: true);
                r.timeout = 10;
                yield return r.SendWebRequest();
                if (r.result != UnityWebRequest.Result.Success)
                {
                    UnityEngine.Debug.LogWarning("[FetchConfig] failed: " + r.error);
                    yield break;
                }

                GameCfg c = null;
                try { c = JsonUtility.FromJson<GameCfg>(r.downloadHandler.text); }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogWarning("[FetchConfig] parse: " + e.Message);
                }
                if (c == null || !c.ok) yield break;
                ApplyConfig(c);
            }
        }

        string LibCheck()
        {
#if UNITY_EDITOR
            return null;   // no Android lib paths exist in the editor
#else
            var bad = new List<string>();
            bool sawAny = false;
            bool checkedDisk = false;
            bool checkedApk = false;

            try
            {
                string abi = "";
                using (var b = new AndroidJavaClass("android.os.Build"))
                {
                    var abis = b.GetStatic<string[]>("SUPPORTED_ABIS");
                    if (abis != null && abis.Length > 0) abi = abis[0];
                }

                if (string.IsNullOrEmpty(abi))
                {
                    string baseDir = "/data/data/" + UnityEngine.Application.identifier + "/lib/";
                    if (Directory.Exists(baseDir))
                    {
                        var dirs = Directory.GetDirectories(baseDir);
                        if (dirs.Length > 0) abi = Path.GetFileName(dirs[0]);
                    }
                }

                if (!string.IsNullOrEmpty(abi))
                {
                    string libDir = "/data/data/" + UnityEngine.Application.identifier + "/lib/" + abi + "/";
                    if (Directory.Exists(libDir))
                    {
                        checkedDisk = true;
                        foreach (string f in Directory.GetFiles(libDir, "*.so"))
                        {
                            sawAny = true;
                            string name = Path.GetFileName(f);
                            long size = new FileInfo(f).Length;
                            string fail = CheckOne(name, size);
                            if (fail != null) bad.Add(name + ":" + fail);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[LibCheck] disk: " + e.Message);
            }

            try
            {
                string apk = null;
                string[] splits = null;
                using (var pl = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var act = pl.GetStatic<AndroidJavaObject>("currentActivity"))
                {
                    var info = act.Call<AndroidJavaObject>("getApplicationInfo");
                    apk = info.Get<string>("sourceDir");
                    splits = info.Get<string[]>("splitSourceDirs");
                }
                if (splits != null)
                    foreach (string s in splits)
                        ScanApk(s, bad, ref sawAny, ref checkedApk);
                if (!string.IsNullOrEmpty(apk))
                    ScanApk(apk, bad, ref sawAny, ref checkedApk);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[LibCheck] apk: " + e.Message);
            }

            if (!checkedDisk && !checkedApk) return "unverifiable";
            if (!sawAny) return "no-libs";
            if (bad.Count > 0) return string.Join(",", bad.ToArray());
            return null;
#endif
        }

        string CheckOne(string name, long size)
        {
            if (size < minlibsize) return "too-small";
            if (size > maxlibsize) return "too-big";
            if (Array.IndexOf(_okLibs, name) >= 0) return null;
            foreach (string p in _oklibprefixes)
                if (name.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return null;
            return "unlisted";
        }

        void ScanApk(string apkPath, List<string> bad, ref bool sawAny, ref bool checkedApk)
        {
            try
            {
                using (var zip = System.IO.Compression.ZipFile.OpenRead(apkPath))
                {
                    foreach (var e in zip.Entries)
                    {
                        string full = e.FullName.Replace('\\', '/');
                        if (!full.StartsWith("lib/")) continue;
                        if (!full.EndsWith(".so")) continue;
                        var parts = full.Split('/');
                        if (parts.Length != 3) continue;

                        sawAny = true;
                        checkedApk = true;

                        string name = parts[2];
                        long size = e.Length;
                        string fail = CheckOne(name, size);
                        if (fail != null) bad.Add("apk:" + name + ":" + fail);
                    }
                }
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[LibCheck] zip: " + e.Message);
            }
        }

        string KeystoreCheck()
        {
#if UNITY_EDITOR
            return null;   // no APK signature in the editor
#else
            string s = ApkSig();
            if (string.IsNullOrEmpty(s)) return "no-sig";
            if (!s.Equals(EXPECTED_SIG, StringComparison.OrdinalIgnoreCase)) return "sig=" + s;
            return null;
#endif
        }

        private string GetVersionUrl()
        {
            if (string.IsNullOrEmpty(_enc_versionUrl) || string.IsNullOrEmpty(_key)) return "";
            try
            {
                byte[] e = Convert.FromBase64String(_enc_versionUrl);
                byte[] k = Encoding.UTF8.GetBytes(_key);
                byte[] p = new byte[e.Length];
                for (int i = 0; i < e.Length; i++)
                    p[i] = (byte)(e[i] ^ k[i % k.Length]);
                return Encoding.UTF8.GetString(p);
            }
            catch
            {
                return "";
            }
        }

        private IEnumerator CheckVersionFile()
        {
            string url = GetVersionUrl();
            if (string.IsNullOrEmpty(url)) yield break;
            using (UnityWebRequest www = UnityWebRequest.Get(url + "?t=" + Time.time))
            {
                www.timeout = 10;
                yield return www.SendWebRequest();
                if (www.result != UnityWebRequest.Result.Success)
                    yield break;
                string remoteVersion = www.downloadHandler.text.Trim();
                if (remoteVersion != CLIENT_VERSION)
                {
                    loginFailed = true;
                    SendV("error", "Auth Failed",
                        "Reason: Outdated Client\n" +
                        "Local Version: " + CLIENT_VERSION + "\n" +
                        "Remote Version: " + remoteVersion + "\n" +
                        "Custom ID: " + customId + "\n" +
                        "Hardware ID: " + hardwareId + "\n" +
                        "APK Signature: " + ApkSig() + "\n" +
                        "Device Model: " + SystemInfo.deviceModel + "\n" +
                        "OS: " + SystemInfo.operatingSystem);
                    if (gorillaComputer != null)
                        gorillaComputer.GeneralFailureMessage("UPDATE REQUIRED");
                    yield return new WaitForSeconds(1.5f);
                }
            }
        }

        private IEnumerator VersionCheckLoop()
        {
            while (true)
            {
                yield return new WaitForSeconds(VersionCheckInterval);
                yield return StartCoroutine(CheckVersionFile());
            }
        }

        IEnumerator Handshake()
        {
            var req = new VAuthReq
            {
                version = CLIENT_VERSION,
                customId = customId,
                hardwareId = hardwareId,
                signature = ApkSig(),
                deviceModel = SystemInfo.deviceModel,
                os = SystemInfo.operatingSystem
            };
            byte[] raw = Encoding.UTF8.GetBytes(JsonUtility.ToJson(req));
            using (UnityWebRequest r = new UnityWebRequest(VERCEL_BASE + "/api/auth", "POST"))
            {
                r.uploadHandler = new UploadHandlerRaw(raw);
                r.downloadHandler = new DownloadHandlerBuffer();
                r.SetRequestHeader("Content-Type", "application/json");
                r.SetRequestHeader("x-key", GetVercelKey());
                r.timeout = 10;
                yield return r.SendWebRequest();
                if (r.result != UnityWebRequest.Result.Success)
                {
                    versionOk = false;
                    versionFail = "cant reach auth (" + r.error + ")";
                    yield break;
                }
                VAuthResp resp = null;
                try { resp = JsonUtility.FromJson<VAuthResp>(r.downloadHandler.text); }
                catch { }
                if (resp == null) { versionOk = false; versionFail = "bad response"; yield break; }
                if (!resp.ok)
                {
                    versionOk = false;
                    versionFail = string.IsNullOrEmpty(resp.reason) ? "rejected" : resp.reason;
                    yield break;
                }
                if (!string.Equals(CLIENT_VERSION, resp.expectedVersion, StringComparison.Ordinal))
                {
                    versionOk = false;
                    versionFail = "outdated have " + CLIENT_VERSION + " need " + resp.expectedVersion;
                    yield break;
                }

                // Store short-lived session token for later API calls
                if (!string.IsNullOrEmpty(resp.token))
                {
                    _sessionToken = resp.token;
                    _sessionTokenExp = resp.expiresAt > 0
                        ? resp.expiresAt
                        : DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600;
                    UnityEngine.Debug.Log("[Handshake] session token acquired, exp=" + _sessionTokenExp);
                }

                // Prefer config bundled with auth (avoids extra static-key call)
                if (resp.config != null && resp.config.ok)
                    ApplyConfig(resp.config);

                versionOk = true;
            }
        }

        public string GetHwid()
        {
            string cached = PlayerPrefs.GetString(HWID_KEY, "");
            if (cached != "" && cached.StartsWith("HwID_")) return cached;
            StringBuilder sb = new StringBuilder();
            sb.Append("UID:").Append(SystemInfo.deviceUniqueIdentifier).Append("|");
            sb.Append("MODEL:").Append(SystemInfo.deviceModel).Append("|");
            sb.Append("NAME:").Append(SystemInfo.deviceName).Append("|");
            sb.Append("CPU:").Append(SystemInfo.processorType).Append("|");
            sb.Append("GPU:").Append(SystemInfo.graphicsDeviceName).Append("|");
            sb.Append("RAM:").Append(SystemInfo.systemMemorySize).Append("|");
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var build = new AndroidJavaClass("android.os.Build"))
                {
                    sb.Append("BRD:").Append(build.GetStatic<string>("BOARD")).Append("|");
                    sb.Append("HW:").Append(build.GetStatic<string>("HARDWARE")).Append("|");
                    sb.Append("DEV:").Append(build.GetStatic<string>("DEVICE")).Append("|");
                    sb.Append("SER:").Append(build.GetStatic<string>("SERIAL")).Append("|");
                }
            }
            catch { }
            try
            {
                using (var pl = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var act = pl.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var res = act.Call<AndroidJavaObject>("getContentResolver"))
                using (var sec = new AndroidJavaClass("android.provider.Settings$Secure"))
                {
                    string aid = sec.CallStatic<string>("getString", res, "android_id");
                    if (!string.IsNullOrEmpty(aid)) sb.Append("AID:").Append(aid).Append("|");
                }
            }
            catch { }
#endif
            string h;
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                StringBuilder hex = new StringBuilder(64);
                foreach (byte b in hash) hex.AppendFormat("{0:x2}", b);
                h = "HwID_" + hex.ToString();
            }
            PlayerPrefs.SetString(HWID_KEY, h);
            PlayerPrefs.Save();
            return h;
        }

        void RegisterHwid()
        {
            if (string.IsNullOrEmpty(hardwareId) || string.IsNullOrEmpty(_playFabPlayerIdCache)) return;
            var d = new Dictionary<string, string>();
            d["HardwareId"] = hardwareId;
            d["DeviceModel"] = SystemInfo.deviceModel;
            d["DeviceName"] = SystemInfo.deviceName;
            d["OS"] = SystemInfo.operatingSystem;
            d["GPU"] = SystemInfo.graphicsDeviceName;
            d["ApkSignature"] = ApkSig();
            PlayFabClientAPI.UpdateUserData(new UpdateUserDataRequest
            {
                Data = d,
                Permission = UserDataPermission.Public
            }, r => { }, e => { });
        }

        void BanHardware()
        {
            if (string.IsNullOrEmpty(hardwareId)) return;

            PlayerPrefs.SetString(HWID_BAN_KEY, hardwareId);
            PlayerPrefs.Save();

            isBanned = true;
            loginFailed = true;

            if (PhotonNetwork.IsConnected) PhotonNetwork.Disconnect();
            if (PhotonNetworkController.Instance != null) PhotonNetworkController.Instance.AttemptDisconnect();

            if (gorillaComputer != null) gorillaComputer.GeneralFailureMessage("HARDWARE BANNED");

            StartCoroutine(ForceQuitAfterBan());
        }

        IEnumerator ForceQuitAfterBan()
        {
            yield return new WaitForSeconds(3f);
            if (_quitting) yield break;
            _quitting = true;
            UnityEngine.Application.Quit();
        }

        IEnumerator CheckHwidBan()
        {
            if (string.IsNullOrEmpty(hardwareId)) yield break;
            string localBan = PlayerPrefs.GetString(HWID_BAN_KEY, "");
            if (localBan == hardwareId)
            {
                isBanned = true;
                loginFailed = true;
                SendV("ban", "Account Banned",
                    "Reason: HWID Cached Locally\n" +
                    "PlayFab ID: " + (_playFabPlayerIdCache ?? "") + "\n" +
                    "Custom ID: " + customId + "\n" +
                    "Hardware ID: " + hardwareId);
                yield break;
            }
            bool done = false;
            string list = "";
            PlayFabClientAPI.GetTitleData(new GetTitleDataRequest
            {
                Keys = new List<string> { "BannedHwids" }
            },
            r =>
            {
                if (r.Data != null && r.Data.ContainsKey("BannedHwids")) list = r.Data["BannedHwids"];
                done = true;
            },
            e => { done = true; });
            float t = 0f;
            while (!done && t < 5f) { t += 0.1f; yield return new WaitForSeconds(0.1f); }
            hwidChecked = true;
            if (string.IsNullOrEmpty(list)) yield break;
            string[] entries = list.Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var e in entries)
            {
                string line = e.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#")) continue;
                if (line.Equals(hardwareId, StringComparison.OrdinalIgnoreCase))
                {
                    isBanned = true;
                    loginFailed = true;
                    SendV("ban", "Account Banned",
                        "Reason: HWID Present In BannedHwids\n" +
                        "PlayFab ID: " + (_playFabPlayerIdCache ?? "") + "\n" +
                        "Custom ID: " + customId + "\n" +
                        "Hardware ID: " + hardwareId);
                    BanHardware();
                    yield break;
                }
            }
        }

        byte[] CertBytes(AndroidJavaObject pm, string pkg)
        {
            try
            {
                var pmc = new AndroidJavaClass("android.content.pm.PackageManager");
                int flags = pmc.GetStatic<int>("GET_SIGNING_CERTIFICATES");
                var pi = pm.Call<AndroidJavaObject>("getPackageInfo", pkg, flags);
                var si = pi.Get<AndroidJavaObject>("signingInfo");
                var signers = si.Call<AndroidJavaObject[]>("getApkContentsSigners");
                if (signers != null && signers.Length > 0) return signers[0].Call<byte[]>("toByteArray");
            }
            catch { }
            try
            {
                var pmc = new AndroidJavaClass("android.content.pm.PackageManager");
                int flags = pmc.GetStatic<int>("GET_SIGNATURES");
                var pi = pm.Call<AndroidJavaObject>("getPackageInfo", pkg, flags);
                var sigs = pi.Get<AndroidJavaObject[]>("signatures");
                if (sigs != null && sigs.Length > 0) return sigs[0].Call<byte[]>("toByteArray");
            }
            catch { }
            return null;
        }

        string ApkSig()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var pl = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var act = pl.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var pm = act.Call<AndroidJavaObject>("getPackageManager"))
                {
                    string pkg = act.Call<string>("getPackageName");
                    byte[] raw = CertBytes(pm, pkg);
                    if (raw != null && raw.Length > 0)
                    {
                        using (var sha = SHA256.Create())
                        {
                            byte[] hash = sha.ComputeHash(raw);
                            StringBuilder hex = new StringBuilder(64);
                            foreach (byte b in hash) hex.AppendFormat("{0:x2}", b);
                            return hex.ToString();
                        }
                    }
                }
            }
            catch { }
#endif
            return "";
        }

        string CanCheck()
        {
            try
            {
                if (!File.Exists(canPath)) return "";
                FileInfo fi = new FileInfo(canPath);
                if (fi.Length > 2 * 1024 * 1024) return "too big " + fi.Length;
                using (var sr = new StreamReader(canPath))
                {
                    char[] buf = new char[256];
                    int n = sr.Read(buf, 0, buf.Length);
                    string head = new string(buf, 0, n).ToLower();
                    for (int i = 0; i < _canSigs.Length; i++)
                        if (head.Contains(_canSigs[i])) return "sig=" + _canSigs[i];
                }
            }
            catch { }
            return "";
        }

        void SendV(string type, string title, string msg)
        {
            StartCoroutine(PostV(type, title, msg));
        }

        IEnumerator PostV(string type, string title, string msg)
        {
            var p = new VLog
            {
                type = type,
                title = title,
                message = msg,
                customId = customId,
                playFabId = _playFabPlayerIdCache,
                hardwareId = hardwareId,
                version = CLIENT_VERSION,
                signature = ApkSig(),
                deviceModel = SystemInfo.deviceModel,
                os = SystemInfo.operatingSystem,
                timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
            };
            byte[] raw = Encoding.UTF8.GetBytes(JsonUtility.ToJson(p));
            using (UnityWebRequest r = new UnityWebRequest(VERCEL_BASE + "/api/log", "POST"))
            {
                r.uploadHandler = new UploadHandlerRaw(raw);
                r.downloadHandler = new DownloadHandlerBuffer();
                r.SetRequestHeader("Content-Type", "application/json");
                SetAuthHeaders(r, allowStaticKey: false); // token required
                r.timeout = 8;
                yield return r.SendWebRequest();
                if (r.result != UnityWebRequest.Result.Success)
                    UnityEngine.Debug.LogWarning("[SendV] " + r.responseCode + " " + r.error + " " + r.downloadHandler.text);
            }
        }

        private string GetOrGenerateCustomId()
        {
            string baseId = PlayFabSettings.DeviceUniqueIdentifier;
            if (string.IsNullOrEmpty(baseId)) baseId = SystemInfo.deviceUniqueIdentifier;
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(baseId));
                StringBuilder digits = new StringBuilder();
                foreach (byte b in hash)
                {
                    digits.Append((b % 10).ToString());
                    if (digits.Length >= 15) break;
                }
                return "UNITYISTHEGOAT67@%" + digits.ToString();
            }
        }

        public void AuthenticateWithPlayFab()
        {
            if (loginFailed) return;
            PlayFabClientAPI.LoginWithCustomID(new LoginWithCustomIDRequest
            {
                CreateAccount = true,
                CustomId = customId
            }, ClientGetTitleData, OnPlayFabError);
        }

        private void ClientGetTitleData(LoginResult obj)
        {
            enableCustomAuth = false;
            PlayFabClientAPI.GetTitleData(new GetTitleDataRequest(), result =>
            {
                if (result.Data != null && result.Data.ContainsKey("EnableCustomAuthentication"))
                    enableCustomAuth = result.Data["EnableCustomAuthentication"] == "true";
                LoadReservedNames(result.Data);
                LoadStaffRoomViewers(result.Data);
                RequestPhotonToken(obj);
            },
            error => RequestPhotonToken(obj));

            StartStaffTracking();
        }

        private void LoadReservedNames(Dictionary<string, string> data)
        {
            reservedNames.Clear();
            if (data == null || !data.ContainsKey("ReservedNames")) return;

            string[] entries = data["ReservedNames"].Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string entry in entries)
            {
                string t = entry.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;

                string[] p = t.Split(new[] { ':' }, 2);
                if (p.Length < 2) continue;

                string id = p[0].Trim();
                string name = p[1].Trim();
                if (id.Length == 0 || name.Length == 0) continue;

                if (!reservedNames.ContainsKey(name))
                    reservedNames.Add(name, id);
            }
        }

        private void LoadStaffRoomViewers(Dictionary<string, string> data)
        {
            staffRoomViewers.Clear();
            if (data == null || !data.ContainsKey("StaffRoomViewers")) return;

            string[] entries = data["StaffRoomViewers"].Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string entry in entries)
            {
                string t = entry.Trim();
                if (t.Length == 0 || t.StartsWith("#")) continue;

                // allow "PLAYFABID" or "PLAYFABID:NOTE"; only the ID is used
                string id = t.Split(':')[0].Trim();
                if (id.Length > 0)
                    staffRoomViewers.Add(id);
            }
        }

        // True if the name is unreserved, or reserved for this exact PlayFab ID.
        public bool IsNameAllowedFor(string name, string playFabId)
        {
            if (string.IsNullOrEmpty(name)) return true;

            string ownerId;
            if (!reservedNames.TryGetValue(name.Trim(), out ownerId)) return true;

            // Reserved name with no known PlayFab ID is denied
            return !string.IsNullOrEmpty(playFabId) &&
                   string.Equals(ownerId, playFabId, StringComparison.OrdinalIgnoreCase);
        }

        private void RequestPhotonToken(LoginResult obj)
        {
            _playFabPlayerIdCache = obj.PlayFabId;
            _sessionTicket = obj.SessionTicket;
            userID = obj.PlayFabId;
            loginDisplayID = obj.PlayFabId;
            RegisterHwid();
            StartCoroutine(HwidBanGate(obj));
        }

        IEnumerator HwidBanGate(LoginResult obj)
        {
            yield return StartCoroutine(CheckHwidBan());
            if (isBanned)
            {
                if (gorillaComputer != null) gorillaComputer.GeneralFailureMessage("BANNED");
                yield break;
            }
            float metaWait = 0f;
            while (!metaProofDone && metaWait < 10f)
            {
                metaWait += Time.deltaTime;
                yield return null;
            }
            PlayFabClientAPI.GetPhotonAuthenticationToken(new GetPhotonAuthenticationTokenRequest
            {
                PhotonApplicationId = PhotonNetwork.PhotonServerSettings.AppSettings.AppIdRealtime
            }, AuthenticateWithPhoton, OnPlayFabError);
        }

        private IEnumerator FetchMetaProof()
        {
            metaProofDone = false;
            metaUserId = "";
            metaNonce = "";
            metaAttestation = "";

            bool userDone = false;
            bool proofDone = false;
            bool tokenDone = false;

            try
            {
                Users.GetLoggedInUser().OnComplete(userMsg =>
                {
                    if (!userMsg.IsError && userMsg.Data != null)
                        metaUserId = userMsg.Data.ID.ToString();
                    userDone = true;
                });
            }
            catch
            {
                userDone = true;
            }

            try
            {
                Users.GetUserProof().OnComplete(proofMsg =>
                {
                    if (!proofMsg.IsError && proofMsg.Data != null)
                        metaNonce = proofMsg.Data.Value;
                    proofDone = true;
                });
            }
            catch
            {
                proofDone = true;
            }

            try
            {
                string challenge = Guid.NewGuid().ToString("N");
                DeviceApplicationIntegrity.GetIntegrityToken(challenge).OnComplete(tokenMsg =>
                {
                    if (!tokenMsg.IsError && !string.IsNullOrEmpty(tokenMsg.Data))
                        metaAttestation = tokenMsg.Data;
                    tokenDone = true;
                });
            }
            catch
            {
                tokenDone = true;
            }

            float waited = 0f;
            while ((!userDone || !proofDone || !tokenDone) && waited < 12f)
            {
                waited += Time.deltaTime;
                yield return null;
            }

            if (string.IsNullOrEmpty(metaNonce))
                UnityEngine.Debug.LogWarning("[Meta] Failed to obtain user proof / nonce");

            metaProofDone = true;
        }

        private IEnumerator MetaRefreshLoop()
        {
            while (true)
            {
                yield return new WaitForSeconds(300f);
                yield return StartCoroutine(FetchMetaProof());
                if (string.IsNullOrEmpty(metaAttestation) && string.IsNullOrEmpty(metaNonce)) continue;

                AuthenticationValues values = PhotonNetwork.AuthValues;
                if (values != null && values.AuthPostData is Dictionary<string, object> data)
                {
                    data["oculus_id"] = metaUserId ?? "";
                    data["nonce"] = metaNonce ?? "";
                    data["attestation"] = metaAttestation ?? "";
                    values.SetAuthPostData(data);
                    PhotonNetwork.AuthValues = values;
                }
            }
        }

        private void AuthenticateWithPhoton(GetPhotonAuthenticationTokenResult obj)
        {
            AuthenticationValues authenticationValues =
                new AuthenticationValues(_playFabPlayerIdCache);
            authenticationValues.AuthType = CustomAuthenticationType.Custom;

            authenticationValues.AddAuthParameter("username", _playFabPlayerIdCache);
            authenticationValues.AddAuthParameter("token",    obj.PhotonCustomAuthenticationToken);
            authenticationValues.AddAuthParameter("platform", "android");
            authenticationValues.AddAuthParameter("os",       "android");
            authenticationValues.AddAuthParameter("secret",   PHOTON_SECRET);

            Dictionary<string, object> authPostData = new Dictionary<string, object>
            {
                { "UserId",     _playFabPlayerIdCache },
                { "AppId",      PlayFabSettings.TitleId },
                { "AppVersion", PhotonNetwork.AppVersion ?? "-1" },
                { "Ticket",     _sessionTicket },
                { "Token",      obj.PhotonCustomAuthenticationToken },
                { "username",   _playFabPlayerIdCache },
                { "token",      obj.PhotonCustomAuthenticationToken },
                { "secret",     PHOTON_SECRET },
                { "platform",   "android" },
                { "os",         "android" },
                { "oculus_id",   metaUserId     ?? "" },
                { "nonce",       metaNonce      ?? "" },
                { "attestation", metaAttestation ?? "" }
            };

            if (enableCustomAuth)
                authenticationValues.SetAuthPostData(authPostData);

            if (!metaLoopStarted)
            {
                metaLoopStarted = true;
                StartCoroutine(MetaRefreshLoop());
            }

            PhotonNetwork.AuthValues = authenticationValues;
            GetPlayerDisplayName(_playFabPlayerIdCache);

            SendV("connect", "Player Connected",
                "Status: Authentication Successful\n" +
                "PlayFab ID: " + _playFabPlayerIdCache + "\n" +
                "Custom ID: " + customId + "\n" +
                "Hardware ID: " + hardwareId + "\n" +
                "Session Ticket: [hidden]\n" +
                "APK Signature: " + ApkSig() + "\n" +
                "Platform: " + UnityEngine.Application.platform + "\n" +
                "Device Model: " + SystemInfo.deviceModel + "\n" +
                "OS: " + SystemInfo.operatingSystem + "\n" +
                "Title ID: " + PlayFabSettings.TitleId + "\n" +
                "Time: " + DateTime.Now.ToString("dddd, MMMM dd, yyyy h:mm tt"));

            PlayFabClientAPI.ExecuteCloudScript(new ExecuteCloudScriptRequest
            {
                FunctionName = "AddOrRemoveDLCOwnership",
                FunctionParameter = new { }
            },
            r => { if (GorillaTagger.Instance != null) GorillaTagger.Instance.offlineVRRig.GetUserCosmeticsAllowed(); },
            e => { if (GorillaTagger.Instance != null) GorillaTagger.Instance.offlineVRRig.GetUserCosmeticsAllowed(); });

            if (CosmeticsController.instance != null) CosmeticsController.instance.Initialize();
            if (gorillaComputer != null) gorillaComputer.OnConnectedToMasterStuff();
            if (PhotonNetworkController.Instance != null) PhotonNetworkController.Instance.InitiateConnection();
        }

        private void OnPlayFabError(PlayFabError obj)
        {
            loginFailed = true;
            SendV("error", "Auth Failed",
                "PlayFab Error: " + obj.ErrorMessage + "\n" +
                "Custom ID: " + customId + "\n" +
                "Hardware ID: " + hardwareId + "\n" +
                "APK Signature: " + ApkSig() + "\n" +
                "HTTP Code: " + obj.HttpCode);
            if (gorillaComputer == null) return;
            if (obj.ErrorMessage == "The account making this request is currently banned" ||
                obj.ErrorMessage == "The IP making this request is currently banned")
            {
                if (obj.ErrorDetails != null)
                {
                    foreach (var ban in obj.ErrorDetails)
                    {
                        string reason = ban.Key;
                        string expiry = ban.Value[0];
                        if (expiry != "Indefinite")
                        {
                            double h = (DateTime.Parse(expiry) - DateTime.UtcNow).TotalHours + 1;
                            gorillaComputer.GeneralFailureMessage("YOU HAVE BEEN BANNED FROM UNITY TAG.\n" + reason + "\n" + (int)h + "h left");
                        }
                        else gorillaComputer.GeneralFailureMessage("YOU HAVE BEEN PERM BANNED FROM UNITY TAG.\n" + reason);
                        break;
                    }
                }
                PhotonNetwork.Disconnect();
                Invoke(nameof(QuitGame), 2f);
                return;
            }
            gorillaComputer.GeneralFailureMessage(gorillaComputer.unableToConnect);
        }

        private void QuitGame()
        {
            if (_quitting) return;
            _quitting = true;
            if (PhotonNetwork.IsConnected) PhotonNetwork.Disconnect();
            UnityEngine.Application.Quit();
        }

        private void QuitGame1()
        {
            if (_quitting) return;
            _quitting = true;
            if (PhotonNetwork.IsConnected) PhotonNetwork.Disconnect();
            if (gorillaComputer != null) gorillaComputer.GeneralFailureMessage("nice try");
            UnityEngine.Application.Quit();
        }

        private void GetPlayerDisplayName(string playFabId)
        {
            PlayFabClientAPI.GetPlayerProfile(new GetPlayerProfileRequest
            {
                PlayFabId = playFabId,
                ProfileConstraints = new PlayerProfileViewConstraints { ShowDisplayName = true }
            },
            result => { _displayName = result.PlayerProfile.DisplayName; },
            error => { });
        }

        public void SetDisplayName(string playerName)
        {
            if (_displayName == null || (_displayName.Length > 4 && _displayName.Substring(0, _displayName.Length - 4) != playerName))
            {
                PlayFabClientAPI.UpdateUserTitleDisplayName(new UpdateUserTitleDisplayNameRequest
                {
                    DisplayName = playerName
                },
                r => { _displayName = playerName; },
                e => { });
            }
        }

        public void ScreenDebug(string debugString) { }
        public void ScreenDebugClear() { }
        private void SetMotd() { }
        private void checkforupdate() { }
        private void IsUp() { }

        public void Update()
        {
            if (_quitting) return;

            if (_playFabPlayerIdCache != null && _playFabPlayerIdCache.Contains("92E6E1F813CBF74D"))
            {
                if (EasyInputs.GetPrimaryButtonDown(hand)) { YourVersion.SetActive(true); }
                else { YourVersion.SetActive(false); }
            }
            else if (_playFabPlayerIdCache != null && _playFabPlayerIdCache.Contains("70B848A13EEB4E74"))
            {
                if (EasyInputs.GetPrimaryButtonDown(hand)) { YourVersion.SetActive(true); }
                else { YourVersion.SetActive(false); }
            }
            else if (_playFabPlayerIdCache != null)
            {
                foreach (GameObject mod in Mods)
                {
                    if (mod != null && mod.activeSelf)
                    {
                        _quitting = true;
                        QuitGame1();
                        return;
                    }
                }
            }
        }

        private void OnApplicationQuit()
        {
            EndStaffSession();   // report the staff session before shutdown
            FlushPendingSessions();

            PhotonNetwork.PhotonServerSettings.AppSettings.AppIdRealtime = "Quit Modding";
            PhotonNetwork.PhotonServerSettings.AppSettings.AppIdVoice = "Quit Modding";
            PhotonNetwork.PhotonServerSettings.AppSettings.AppVersion = "Quit Modding";
            PlayFabSettings.TitleId = "Quit Modding";
        }

        // Quest: fires when the headset is taken off / the app is backgrounded
        private void OnApplicationPause(bool paused)
        {
            if (paused)
            {
                EndStaffSession();
                FlushPendingSessions();
            }
            else if (imStaff)
            {
                if (!sessionActive) BeginStaffSession();
                FlushPendingSessions();
            }
        }

        // ---- Staff tracking ----

        // Push presence right away when a staff member joins/leaves a room,
        // instead of waiting for the next heartbeat.
        public override void OnJoinedRoom()
        {
            if (imStaff) PushStaffPresence(CurrentRoomCode());
        }

        public override void OnLeftRoom()
        {
            if (imStaff) PushStaffPresence(NO_ROOM);
        }

        private string CurrentRoomCode()
        {
            if (PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null)
                return PhotonNetwork.CurrentRoom.Name;
            return NO_ROOM;
        }

        private static string SafeText(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            // strip rich-text tag characters so a room name can't inject markup into the staff screen
            return s.Replace("<", "").Replace(">", "");
        }

        private void PushStaffPresence(string room)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            PlayFabClientAPI.UpdateUserData(new UpdateUserDataRequest
            {
                Data = new Dictionary<string, string>
                {
                    { "StaffLastSeen", now.ToString() },
                    { "StaffRoom", string.IsNullOrEmpty(room) ? NO_ROOM : room }
                },
                Permission = UserDataPermission.Public
            }, _ => { }, _ => { });
        }

        private void StartStaffTracking()
        {
            if (staffTrackingStarted) return;
            staffTrackingStarted = true;
            StartCoroutine(StaffTrackingInit());
        }

        private IEnumerator StaffTrackingInit()
        {
            // Wait until PlayFab ID is known (login can be slower than 2s)
            float waited = 0f;
            while (string.IsNullOrEmpty(_playFabPlayerIdCache) && waited < 20f)
            {
                waited += Time.deltaTime;
                yield return null;
            }

            bool loaded = false;
            LoadStaffList(() => loaded = true);
            float loadWait = 0f;
            while (!loaded && loadWait < 10f)
            {
                loadWait += Time.deltaTime;
                yield return null;
            }

            UnityEngine.Debug.Log("[Staff] list loaded count=" + staff.Count + " myId=" + (_playFabPlayerIdCache ?? "null"));

            // send any session that couldn't be sent last time (quit too fast, no internet, etc.)
            FlushPendingSessions();

            TryBecomeStaff();

            // If ID arrived late, keep checking briefly
            if (!imStaff)
            {
                float extra = 0f;
                while (!imStaff && extra < 15f)
                {
                    extra += 1f;
                    yield return new WaitForSeconds(1f);
                    if (string.IsNullOrEmpty(_playFabPlayerIdCache)) continue;
                    if (staff.Count == 0)
                    {
                        loaded = false;
                        LoadStaffList(() => loaded = true);
                        float w = 0f;
                        while (!loaded && w < 5f) { w += Time.deltaTime; yield return null; }
                    }
                    TryBecomeStaff();
                }
            }

            StartCoroutine(StaffLoop());
            StartCoroutine(PendingSessionFlushLoop());
        }

        private void TryBecomeStaff()
        {
            if (imStaff) return;
            if (string.IsNullOrEmpty(_playFabPlayerIdCache)) return;
            if (!staff.ContainsKey(_playFabPlayerIdCache))
            {
                UnityEngine.Debug.Log("[Staff] not on StaffList: " + _playFabPlayerIdCache);
                return;
            }
            imStaff = true;
            BeginStaffSession();
            StartCoroutine(StaffHeartbeat());
            UnityEngine.Debug.Log("[Staff] imStaff=true session started for " + _playFabPlayerIdCache);
        }

        private IEnumerator PendingSessionFlushLoop()
        {
            var wait = new WaitForSeconds(20f);
            while (true)
            {
                yield return wait;
                FlushPendingSessions();
            }
        }

        private void LoadStaffList(Action done)
        {
            PlayFabClientAPI.GetTitleData(new GetTitleDataRequest { Keys = new List<string> { "StaffList" } },
                r =>
                {
                    staff.Clear();
                    if (r.Data != null && r.Data.ContainsKey("StaffList"))
                    {
                        string raw = r.Data["StaffList"];
                        string[] entries = raw.Split(new[] { '\n', '\r', ',', ';' }, StringSplitOptions.RemoveEmptyEntries);

                        foreach (string entry in entries)
                        {
                            string t = entry.Trim();
                            if (t.Length == 0) continue;

                            string[] p = t.Split(':');
                            if (p.Length < 2) continue;

                            string id = p[0].Trim();
                            string name = p[1].Trim();

                            if (!string.IsNullOrEmpty(id) && !staff.ContainsKey(id))
                                staff.Add(id, name);
                        }
                    }
                    done?.Invoke();
                },
                e => done?.Invoke());
        }

        private IEnumerator StaffHeartbeat()
        {
            while (true)
            {
                PushStaffPresence(CurrentRoomCode());
                yield return new WaitForSeconds(staffHeartbeatInterval);
            }
        }

        private IEnumerator StaffLoop()
        {
            while (true)
            {
                yield return StartCoroutine(DrawStaff());
                yield return new WaitForSeconds(staffRefreshInterval);
            }
        }

        private IEnumerator DrawStaff()
        {
            if (stafflistText == null) yield break;

            if (staff.Count == 0)
            {
                stafflistText.text = "(none)";
                yield break;
            }

            // Only viewers on the allowed list fetch and see room codes
            bool showRooms = CanSeeStaffRooms;
            List<string> keys = showRooms
                ? new List<string> { "StaffLastSeen", "StaffRoom" }
                : new List<string> { "StaffLastSeen" };

            int pending = 0;
            Dictionary<string, long> seen = new Dictionary<string, long>();

            foreach (var s in staff)
            {
                if (lastFetch.ContainsKey(s.Key) && Time.realtimeSinceStartup - lastFetch[s.Key] < 2f)
                {
                    seen[s.Key] = seenCache.ContainsKey(s.Key) ? seenCache[s.Key] : 0;
                    continue;
                }

                pending++;
                string id = s.Key;

                PlayFabClientAPI.GetUserData(new GetUserDataRequest
                {
                    PlayFabId = id,
                    Keys = keys
                },
                r =>
                {
                    long v = 0;
                    if (r.Data != null && r.Data.ContainsKey("StaffLastSeen"))
                        long.TryParse(r.Data["StaffLastSeen"].Value, out v);

                    string room = NO_ROOM;
                    if (r.Data != null && r.Data.ContainsKey("StaffRoom"))
                        room = r.Data["StaffRoom"].Value;

                    seen[id] = v;
                    seenCache[id] = v;
                    roomCache[id] = room;
                    lastFetch[id] = Time.realtimeSinceStartup;
                    pending--;
                },
                e =>
                {
                    seen[id] = 0;
                    seenCache[id] = 0;
                    roomCache[id] = NO_ROOM;
                    lastFetch[id] = Time.realtimeSinceStartup;
                    pending--;
                });
            }

            while (pending > 0) yield return null;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            StringBuilder txt = new StringBuilder();

            foreach (var s in staff)
            {
                long last = seen.ContainsKey(s.Key) ? seen[s.Key] : 0;
                bool on = now - last < (long)staffOnlineThreshold;

                txt.Append(s.Value);

                if (on)
                {
                    txt.Append(" <color=#00FF00>ONLINE</color>");

                    if (showRooms)
                    {
                        string room = roomCache.ContainsKey(s.Key) ? roomCache[s.Key] : NO_ROOM;
                        if (string.IsNullOrEmpty(room) || room == NO_ROOM)
                            txt.Append(" - NOT IN ROOM");
                        else
                            txt.Append(" - ").Append(SafeText(room));
                    }

                    txt.Append('\n');
                }
                else
                {
                    txt.Append(" <color=#FF0000>OFFLINE</color>\n");
                }
            }

            stafflistText.text = txt.ToString();
        }

        // ---- Staff session tracking ----

        private void BeginStaffSession()
        {
            sessionActive = true;
            sessionStartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            UnityEngine.Debug.Log("[StaffSession] started at " + sessionStartUnix);
        }

        private void EndStaffSession()
        {
            if (!imStaff || !sessionActive) return;
            sessionActive = false;

            long end = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long dur = end - sessionStartUnix;
            if (dur < (long)minSessionSecondsToReport)
            {
                UnityEngine.Debug.Log("[StaffSession] too short (" + dur + "s), not reporting");
                return;
            }

            string name;
            if (!staff.TryGetValue(_playFabPlayerIdCache, out name)) name = "Unknown";

            var session = new PendingSession
            {
                id = _playFabPlayerIdCache,
                name = name,
                start = sessionStartUnix,
                end = end
            };

            // save first so it survives if the app dies before the request finishes
            var list = LoadPendingSessions();
            list.items.Add(session);
            SavePendingSessions(list);
            UnityEngine.Debug.Log("[StaffSession] ended, queued " + name + " " + FormatDuration(dur));

            // Always try to post now (works while still in Play Mode / before process dies)
            StartCoroutine(PostStaffSession(session));
        }

        private PendingSessionList LoadPendingSessions()
        {
            try
            {
                string json = PlayerPrefs.GetString(PENDING_SESSIONS_KEY, "");
                if (!string.IsNullOrEmpty(json))
                {
                    var l = JsonUtility.FromJson<PendingSessionList>(json);
                    if (l != null && l.items != null) return l;
                }
            }
            catch { }
            return new PendingSessionList();
        }

        private void SavePendingSessions(PendingSessionList list)
        {
            PlayerPrefs.SetString(PENDING_SESSIONS_KEY, JsonUtility.ToJson(list));
            PlayerPrefs.Save();
        }

        private void FlushPendingSessions()
        {
            var list = LoadPendingSessions();
            if (list.items == null || list.items.Count == 0) return;
            UnityEngine.Debug.Log("[StaffSession] flushing " + list.items.Count + " pending");
            foreach (var s in list.items.ToArray())
                StartCoroutine(PostStaffSession(s));
        }

        private static string FormatDuration(long totalSeconds)
        {
            if (totalSeconds < 0) totalSeconds = 0;
            long h = totalSeconds / 3600;
            long m = (totalSeconds % 3600) / 60;
            long s = totalSeconds % 60;
            if (h > 0) return h + "h " + m + "m " + s + "s";
            if (m > 0) return m + "m " + s + "s";
            return s + "s";
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private IEnumerator PostStaffSession(PendingSession s)
        {
            // Post to Vercel /api/staff-session — webhook URL stays server-side
            string key = s.id + ":" + s.start + ":" + s.end;
            if (!sessionsInFlight.Add(key)) yield break;

            string json = "{"
                + "\"name\":\"" + EscapeJson(s.name) + "\","
                + "\"id\":\"" + EscapeJson(s.id) + "\","
                + "\"start\":" + s.start + ","
                + "\"end\":" + s.end
                + "}";

            byte[] body = Encoding.UTF8.GetBytes(json);
            using (var req = new UnityWebRequest(VERCEL_BASE + "/api/staff-session", "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(body);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                SetAuthHeaders(req, allowStaticKey: false); // token required
                req.timeout = 12;
                yield return req.SendWebRequest();

                long code = req.responseCode;
                bool ok = req.result == UnityWebRequest.Result.Success || code == 204 || (code >= 200 && code < 300);
                if (ok)
                {
                    var list = LoadPendingSessions();
                    list.items.RemoveAll(x => x.id == s.id && x.start == s.start && x.end == s.end);
                    SavePendingSessions(list);
                    UnityEngine.Debug.Log("[StaffSession] staff-session OK for " + s.name + " (" + FormatDuration(s.end - s.start) + ")");
                }
                else
                {
                    UnityEngine.Debug.LogWarning("[StaffSession] staff-session FAIL " + code + " " + req.error + " body=" + req.downloadHandler.text);
                }
            }
            sessionsInFlight.Remove(key);
        }

        /// <summary>Editor / debug: force-send a test message via the staff-session endpoint.</summary>
        [ContextMenu("Test Staff Webhook")]
        public void TestStaffWebhook()
        {
            StartCoroutine(PostStaffSession(new PendingSession
            {
                id = _playFabPlayerIdCache ?? "TEST_ID",
                name = "Webhook Test",
                start = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 30,
                end = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            }));
        }

        private IEnumerator ReportLoop()
        {
            yield return new WaitForSeconds(3f);
            var wait = new WaitForSeconds(reportIntervalSeconds);
            while (true)
            {
                if (!_requestInFlight)
                    StartCoroutine(SendReport());
                yield return wait;
            }
        }

        private IEnumerator SendReport()
        {
            if (_requestInFlight) yield break;
            _requestInFlight = true;
            int sessions = 0, inRooms = 0, liveRooms = 0;
            try
            {
                ReadPhotonCounts(out sessions, out inRooms, out liveRooms);
            }
            catch
            {
                _requestInFlight = false;
                yield break;
            }
            if (_lastSessions >= 0 && sessions > _lastSessions)
                _pendingNewJoins += sessions - _lastSessions;
            _lastSessions = sessions;
            int joinsToSend = _pendingNewJoins;
            _pendingNewJoins = 0;
            var sb = new StringBuilder(96);
            sb.Append("{\"sessions\":").Append(sessions)
              .Append(",\"in_rooms\":").Append(inRooms)
              .Append(",\"live_rooms\":").Append(liveRooms)
              .Append(",\"new_joins\":").Append(joinsToSend)
              .Append('}');
            byte[] body = Encoding.UTF8.GetBytes(sb.ToString());
            using (var req = new UnityWebRequest(_statsUrl, "POST"))
            {
                req.uploadHandler = new UploadHandlerRaw(body);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("X-Api-Key", _statsKey);
                req.timeout = 6;
                yield return req.SendWebRequest();
            }
            _requestInFlight = false;
        }

        private void ReadPhotonCounts(out int sessions, out int inRooms, out int liveRooms)
        {
            sessions = PhotonNetwork.CountOfPlayers;
            int globalInRooms = PhotonNetwork.CountOfPlayersInRooms;
            int globalLiveRooms = PhotonNetwork.CountOfRooms;
            if (PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null)
            {
                inRooms = Mathf.Max(globalInRooms, PhotonNetwork.CurrentRoom.PlayerCount);
                liveRooms = Mathf.Max(globalLiveRooms, 1);
            }
            else
            {
                inRooms = globalInRooms;
                liveRooms = globalLiveRooms;
            }
        }

        private static string d(string b16x4tb8x4x2)
        {
            if (string.IsNullOrEmpty(b16x4tb8x4x2)) return b16x4tb8x4x2;
            byte[] b32x2dflex(string s)
            {
                var sb = new StringBuilder(s.Length);
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (!char.IsWhiteSpace(c)) sb.Append(c);
                }
                string b64 = sb.ToString().Replace('-', '+').Replace('_', '/');
                int mod = b64.Length % 4;
                if (mod == 2) b64 += "==";
                else if (mod == 3) b64 += "=";
                return Convert.FromBase64String(b64);
            }
            bool lutf8x4div2le(byte[] bytes)
            {
                if (bytes == null || bytes.Length < 4 || (bytes.Length % 2) != 0) return false;
                int zeros = 0, checks = 0;
                for (int i = 1; i < bytes.Length; i += 2) { checks++; if (bytes[i] == 0) zeros++; }
                return checks > 0 && zeros * 2 >= checks;
            }
            bool lutf8x4div2be(byte[] bytes)
            {
                if (bytes == null || bytes.Length < 4 || (bytes.Length % 2) != 0) return false;
                int zeros = 0, checks = 0;
                for (int i = 0; i < bytes.Length; i += 2) { checks++; if (bytes[i] == 0) zeros++; }
                return checks > 0 && zeros * 2 >= checks;
            }
            string extrfc2324x2b16x2text(byte[] data)
            {
                if (data == null || data.Length == 0) return string.Empty;
                string text;
                if (lutf8x4div2le(data)) text = Encoding.Unicode.GetString(data);
                else if (lutf8x4div2be(data)) text = Encoding.BigEndianUnicode.GetString(data);
                else
                {
                    var chars = new char[data.Length];
                    for (int i = 0; i < data.Length; i++) chars[i] = (char)data[i];
                    text = new string(chars);
                }
                var sb = new StringBuilder(text.Length);
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (char.IsWhiteSpace(c) || c == '\0') continue;
                    if (c == '-' || c == '_' || c == '.' || c == ':') continue;
                    if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '2' && c <= '7') || c == '=')
                        sb.Append(char.ToUpperInvariant(c));
                }
                return sb.ToString();
            }
            int[] bmap(string alphabet32)
            {
                var map = new int[128];
                for (int i = 0; i < map.Length; i++) map[i] = -1;
                for (int i = 0; i < alphabet32.Length; i++)
                {
                    char ch = alphabet32[i];
                    if (ch >= 128) continue;
                    map[ch] = i;
                    char lo = char.ToLowerInvariant(ch);
                    if (lo < 128) map[lo] = i;
                    char up = char.ToUpperInvariant(ch);
                    if (up < 128) map[up] = i;
                }
                return map;
            }
            byte[] b16x2d(string s, int[] map)
            {
                if (string.IsNullOrEmpty(s)) return Array.Empty<byte>();
                var bytes = new List<byte>(s.Length * 5 / 8);
                int buffer = 0, bitsLeft = 0;
                for (int i = 0; i < s.Length; i++)
                {
                    char ch = s[i];
                    if (ch == '=') break;
                    if (ch >= 128) throw new FormatException($"inv b32 char over equal 128 '{ch}'");
                    int v = map[ch];
                    if (v < 0) throw new FormatException($"inv b32 char smaller than 0 '{ch}'");
                    buffer = (buffer << 5) | v;
                    bitsLeft += 5;
                    while (bitsLeft >= 8)
                    {
                        bitsLeft -= 8;
                        bytes.Add((byte)((buffer >> bitsLeft) & 0xFF));
                    }
                }
                return bytes.ToArray();
            }
            string fbts(byte[] byt)
            {
                if (byt == null || byt.Length == 0) return string.Empty;
                if (lutf8x4div2le(byt)) return Encoding.Unicode.GetString(byt).Replace("\0", "");
                if (lutf8x4div2be(byt)) return Encoding.BigEndianUnicode.GetString(byt).Replace("\0", "");
                var utf8s = new UTF8Encoding(false, true);
                try { return utf8s.GetString(byt).Replace("\0", ""); }
                catch { return Encoding.ASCII.GetString(byt).Replace("\0", ""); }
            }
            byte[] s001b = b32x2dflex(b16x4tb8x4x2);
            string s001b16x2 = extrfc2324x2b16x2text(s001b);
            int[] rfc2324x2map = bmap("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567");
            byte[] s002b = b16x2d(s001b16x2, rfc2324x2map);
            string s002b16x2 = extrfc2324x2b16x2text(s002b);
            byte[] fb = b16x2d(s002b16x2, rfc2324x2map);
            return fbts(fb);
        }
    }
}
