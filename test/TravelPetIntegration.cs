using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using LinePutScript.Localization.WPF;

namespace VPET.Evian.Sleep
{
    internal enum SleepTravelPhase
    {
        Idle = 0,
        Travelling = 1,
        Story = 2,
        Settlement = 3
    }

    internal sealed class SleepTravelStatus
    {
        public SleepTravelPhase Phase { get; init; }
        public bool IsPaused { get; init; }
        public string TripId { get; init; } = "";
        public Dictionary<string, int> BackpackTools { get; init; } = new();
    }

    internal sealed class SleepTravelActionResult
    {
        public bool Ok { get; init; }
        public string? Code { get; init; }
        public string? Message { get; init; } = "";
    }

    /// <summary>
    /// 仅在旅行 API 已注册时才通过反射解析 VPet.TravelPet.Interface，
    /// 使 Sleep 在未安装 TravelPet DLC 时也能正常加载，且无需重复携带接口 DLL。
    /// </summary>
    internal sealed class TravelPetApiProxy
    {
        private const string InterfaceAssemblyName = "VPet.TravelPet.Interface";
        private static readonly object TypeLock = new();
        private static bool typesResolved;
        private static InterfaceTypes? cachedTypes;

        private sealed class InterfaceTypes
        {
            public InterfaceTypes(Type apiType, Type phoneAppType)
            {
                ApiType = apiType;
                PhoneAppType = phoneAppType;
            }

            public Type ApiType { get; }
            public Type PhoneAppType { get; }
        }

        private readonly Type apiType;
        private readonly Type phoneAppType;
        private readonly List<(EventInfo Event, Delegate Handler)> subscribedEvents = new();

        public object Raw { get; }

        private TravelPetApiProxy(object raw, InterfaceTypes types)
        {
            Raw = raw;
            apiType = types.ApiType;
            phoneAppType = types.PhoneAppType;
        }

        public static TravelPetApiProxy? TryCreate(object? raw)
        {
            if (raw is null)
                return null;
            try
            {
                var types = GetTypes();
                if (types is null || !types.ApiType.IsInstanceOfType(raw))
                    return null;
                return new TravelPetApiProxy(raw, types);
            }
            catch (Exception ex)
            {
                LogReflectionError("创建代理", ex);
                return null;
            }
        }

        public bool IsReady
        {
            get
            {
                try { return GetProperty<bool>(apiType, Raw, "IsReady"); }
                catch (Exception ex) { LogReflectionError("读取 IsReady", ex); return false; }
            }
        }

        public SleepTravelStatus? GetStatus()
        {
            try
            {
                var method = apiType.GetMethod("GetStatus", Type.EmptyTypes);
                var rawStatus = method?.Invoke(Raw, null);
                if (rawStatus is null)
                    return null;

                var statusType = rawStatus.GetType();
                var phaseValue = GetPropertyValue(statusType, rawStatus, "Phase");
                var phase = phaseValue is null ? 0 : Convert.ToInt32(phaseValue);
                var isPaused = GetProperty<bool>(statusType, rawStatus, "IsPaused");
                var tripId = GetPropertyValue(statusType, rawStatus, "TripId") as string ?? "";
                var tools = new Dictionary<string, int>(StringComparer.Ordinal);
                var rawBackpackTools = GetPropertyValue(statusType, rawStatus, "BackpackTools");
                if (rawBackpackTools is IDictionary rawTools)
                {
                    foreach (DictionaryEntry entry in rawTools)
                    {
                        if (entry.Key is string id && entry.Value is not null)
                        {
                            try { tools[id] = Convert.ToInt32(entry.Value); }
                            catch { }
                        }
                    }
                }
                else if (rawBackpackTools is IEnumerable<KeyValuePair<string, int>> genericTools)
                {
                    foreach (var pair in genericTools)
                        tools[pair.Key] = pair.Value;
                }

                return new SleepTravelStatus
                {
                    Phase = (SleepTravelPhase)Math.Clamp(phase, 0, 3),
                    IsPaused = isPaused,
                    TripId = tripId,
                    BackpackTools = tools
                };
            }
            catch (Exception ex)
            {
                LogReflectionError("读取旅行状态", ex);
                return null;
            }
        }

        public SleepTravelActionResult? PauseTrip(string? reason)
        {
            try
            {
                var method = apiType.GetMethod("PauseTrip", new[] { typeof(string) });
                return ToResult(method?.Invoke(Raw, new object?[] { reason }));
            }
            catch (Exception ex)
            {
                LogReflectionError("暂停旅行", ex);
                return null;
            }
        }

        public SleepTravelActionResult? ResumeTrip()
        {
            try
            {
                var method = apiType.GetMethod("ResumeTrip", Type.EmptyTypes);
                return ToResult(method?.Invoke(Raw, null));
            }
            catch (Exception ex)
            {
                LogReflectionError("继续旅行", ex);
                return null;
            }
        }

        public object? CreatePhoneApp(string id, string title, byte[]? iconBytes, string fallbackGlyph,
            string accentColor, int order, string description, string? badgeText, bool visible, Action onClick)
        {
            try
            {
                var app = Activator.CreateInstance(phoneAppType);
                if (app is null)
                    return null;
                SetProperty(phoneAppType, app, "Id", id);
                SetProperty(phoneAppType, app, "Title", title);
                SetProperty(phoneAppType, app, "IconBytes", iconBytes);
                SetProperty(phoneAppType, app, "FallbackGlyph", fallbackGlyph);
                SetProperty(phoneAppType, app, "AccentColor", accentColor);
                SetProperty(phoneAppType, app, "Order", order);
                if (!UpdatePhoneApp(app, description, badgeText, visible, onClick))
                    return null;
                return app;
            }
            catch (Exception ex)
            {
                LogReflectionError("创建手机入口", ex);
                return null;
            }
        }

        public bool UpdatePhoneApp(object app, string description, string? badgeText, bool visible, Action onClick)
        {
            try
            {
                SetProperty(phoneAppType, app, "Description", description);
                SetProperty(phoneAppType, app, "BadgeText", badgeText);
                SetProperty(phoneAppType, app, "IsVisible", visible);
                SetProperty(phoneAppType, app, "OnClick", onClick);
                return true;
            }
            catch (Exception ex)
            {
                LogReflectionError("更新手机入口", ex);
                return false;
            }
        }

        public bool RegisterPhoneApp(object app)
        {
            try
            {
                var method = apiType.GetMethod("RegisterPhoneApp", new[] { phoneAppType });
                if (method is null)
                    return false;
                method.Invoke(Raw, new[] { app });
                return true;
            }
            catch (Exception ex)
            {
                LogReflectionError("注册手机入口", ex);
                return false;
            }
        }

        public bool UnregisterPhoneApp(string id)
        {
            try
            {
                var method = apiType.GetMethod("UnregisterPhoneApp", new[] { typeof(string) });
                return method?.Invoke(Raw, new object?[] { id }) is bool result && result;
            }
            catch (Exception ex)
            {
                LogReflectionError("注销手机入口", ex);
                return false;
            }
        }

        public bool NotifyPhoneAppsChanged()
        {
            try
            {
                var method = apiType.GetMethod("NotifyPhoneAppsChanged", Type.EmptyTypes);
                if (method is null)
                    return false;
                method.Invoke(Raw, null);
                return true;
            }
            catch (Exception ex)
            {
                LogReflectionError("刷新手机入口", ex);
                return false;
            }
        }

        public void Subscribe(Action onChanged, Action<string> onPaused)
        {
            try
            {
                SubscribeEvent("StateChanged", onChanged);
                SubscribeEvent("SaveReloaded", onChanged);
                SubscribeEvent("ReturnedToIdle", onChanged);
                SubscribeEvent("Paused", onPaused);
            }
            catch (Exception ex)
            {
                LogReflectionError("订阅旅行事件", ex);
            }
        }

        public void Unsubscribe()
        {
            try
            {
                foreach (var (evt, handler) in subscribedEvents)
                {
                    try { evt.RemoveEventHandler(Raw, handler); }
                    catch (Exception ex) { Trace.WriteLine($"Sleep: 取消旅行事件订阅失败：{ex.Message}"); }
                }
                subscribedEvents.Clear();
            }
            catch (Exception ex)
            {
                LogReflectionError("取消旅行事件订阅", ex);
            }
        }

        private void SubscribeEvent(string name, Delegate handler)
        {
            try
            {
                var evt = apiType.GetEvent(name);
                if (evt is null)
                    return;
                Delegate actual = evt.EventHandlerType == handler.GetType()
                    ? handler
                    : Delegate.CreateDelegate(evt.EventHandlerType!, handler.Target, handler.Method);
                evt.AddEventHandler(Raw, actual);
                subscribedEvents.Add((evt, actual));
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 订阅旅行事件 {name} 失败：{ex.Message}");
            }
        }

        private static SleepTravelActionResult? ToResult(object? raw)
        {
            try
            {
                if (raw is null)
                    return null;
                var type = raw.GetType();
                return new SleepTravelActionResult
                {
                    Ok = GetProperty<bool>(type, raw, "Ok"),
                    Code = GetPropertyValue(type, raw, "Code") as string,
                    Message = GetPropertyValue(type, raw, "Message") as string ?? ""
                };
            }
            catch (Exception ex)
            {
                LogReflectionError("解析旅行操作结果", ex);
                return null;
            }
        }

        private static T GetProperty<T>(Type type, object target, string name)
        {
            var value = GetPropertyValue(type, target, name);
            if (value is T typed)
                return typed;
            if (value is null)
                return default!;
            try { return (T)Convert.ChangeType(value, typeof(T)); }
            catch { return default!; }
        }

        private static object? GetPropertyValue(Type type, object target, string name)
        {
            try
            {
                var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                return property?.GetValue(target);
            }
            catch (Exception ex)
            {
                LogReflectionError($"读取属性 {name}", ex);
                return null;
            }
        }

        private static void SetProperty(Type type, object target, string name, object? value)
        {
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property is null)
                return;
            property.SetValue(target, value);
        }

        private static void LogReflectionError(string area, Exception ex)
        {
            Trace.WriteLine($"Sleep: 旅行接口反射调用失败（{area}）：{ex.GetBaseException().Message}");
        }

        private static InterfaceTypes? GetTypes()
        {
            lock (TypeLock)
            {
                if (typesResolved)
                    return cachedTypes;
                try
                {
                    var assembly = AppDomain.CurrentDomain.GetAssemblies()
                        .FirstOrDefault(a => string.Equals(a.GetName().Name, InterfaceAssemblyName, StringComparison.Ordinal));
                    if (assembly is null)
                    {
                        try { assembly = Assembly.Load(new AssemblyName(InterfaceAssemblyName)); }
                        catch { return null; }
                    }
                    var apiType = assembly.GetType("VPet.TravelPet.Interface.ITravelPetApi", throwOnError: false);
                    var phoneAppType = assembly.GetType("VPet.TravelPet.Interface.PhoneAppItem", throwOnError: false);
                    if (apiType is null || phoneAppType is null)
                        return null;
                    cachedTypes = new InterfaceTypes(apiType, phoneAppType);
                    typesResolved = true;
                    return cachedTypes;
                }
                catch (Exception ex)
                {
                    LogReflectionError("解析接口程序集", ex);
                    return null;
                }
            }
        }
    }

    /// <summary>
    /// 通过旅行桌宠公开的 <c>ITravelPetApi</c> 协调睡眠与旅行。
    /// 接口程序集按需反射加载；未安装旅行 DLC 时完全沿用原有睡眠行为，不报错。
    /// </summary>
    internal sealed class TravelPetIntegration
    {
        internal const string DynamicResourceKey = "VPet.TravelPet.Api";
        private static readonly TimeSpan FailureLogInterval = TimeSpan.FromMinutes(1);
        private const string SleepPhoneAppId = "evian.sleep.band";
        private const string SleepPhoneAppIconResource = "VPET.Evian.Sleep.icon.png";
        private static readonly (string Id, int Tier, double Factor)[] TentQualities =
        {
            ("BasicTent", 1, 0.92),
            ("StandardTent", 2, 0.84),
            ("AdvancedTent", 3, 0.75),
        };
        private static readonly byte[]? SleepPhoneAppIcon = LoadPhoneAppIcon();

        private readonly Func<object?> resolveApi;
        private readonly Func<object> getCurrentSave;
        private bool pausedBySleep;
        private string? pausedTripId;
        private object? pausedSave;
        private DateTime lastPauseFailureLogUtc = DateTime.MinValue;
        private TravelPetApiProxy? eventProxy;
        private object? eventApiRaw;
        private TravelPetApiProxy? phoneAppApi;
        private object? phoneAppRaw;
        private bool phoneAppRegistered;
        private string? lastPhoneAppDescription;
        private string? lastPhoneAppBadge;
        private bool? lastPhoneAppVisible;
        private DateTime lastPhoneAppFailureLogUtc = DateTime.MinValue;

        /// <summary>旅行 API 状态、暂停、返回空闲或切换存档时触发；可能来自非 UI 线程。</summary>
        public event Action? Changed;

        public TravelPetIntegration(Func<object?> resolveApi, Func<object> getCurrentSave)
        {
            this.resolveApi = resolveApi;
            this.getCurrentSave = getCurrentSave;
        }

        /// <summary>旅行正在赶路或剧情中，且没有被暂停。用于推迟日程/AutoWork 的恢复。</summary>
        public bool IsTravelRunning
        {
            get
            {
                var status = TryGetStatus();
                return status is
                {
                    Phase: SleepTravelPhase.Travelling or SleepTravelPhase.Story,
                    IsPaused: false
                };
            }
        }

        /// <summary>本次睡眠是否由 Sleep 暂停了一趟旅行。</summary>
        public bool IsPausedBySleep => pausedBySleep;

        /// <summary>本次睡眠期间由旅行背包帐篷提供的休息档位（0 表示没有）。</summary>
        public int CampQualityTier { get; private set; }

        /// <summary>本次睡眠时长系数；没有帐篷时为 1。</summary>
        public double SleepHourFactor { get; private set; } = 1.0;

        public SleepTravelStatus? GetStatusSnapshot() => TryGetStatus();

        /// <summary>
        /// 在进入睡眠前调用。返回 true 表示可以继续睡觉；false 表示本 tick 先不睡，下个 tick 再重试。
        /// </summary>
        public bool TryPrepareSleep()
        {
            ClearOwnership();

            var api = GetCurrentApi();
            if (api is null || !api.IsReady)
                return true;

            SleepTravelStatus? status;
            try
            {
                status = api.GetStatus();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 读取旅行状态失败，沿用原有睡眠行为：{ex.Message}");
                return true;
            }

            if (status is null || !IsActivePhase(status.Phase) || status.IsPaused)
                return true;

            SleepTravelActionResult? result;
            try
            {
                // 与旅行 DLC 自带的冲突原因使用同一文本，避免随后被其冲突检测再次改写暂停原因。
                result = api.PauseTrip("正在睡觉".Translate());
            }
            catch (Exception ex)
            {
                LogPauseFailure(ex.Message);
                return false;
            }

            if (result?.Ok == true)
            {
                pausedBySleep = true;
                pausedTripId = status.TripId;
                pausedSave = getCurrentSave();
                if (status.Phase == SleepTravelPhase.Travelling)
                    DetectCampQuality(status.BackpackTools);
                return true;
            }

            LogPauseFailure(result?.Message ?? "(no result)");
            return false;
        }

        /// <summary>
        /// 在 Sleep 自己唤醒桌宠后调用。只尝试恢复本插件刚才暂停的同一趟旅行，且只尝试一次。
        /// </summary>
        public void ResumeAfterSleep()
        {
            if (!pausedBySleep)
                return;

            string? ownedTripId = pausedTripId;
            object? ownedSave = pausedSave;
            ClearOwnership();

            var api = GetCurrentApi();
            if (api is null || !api.IsReady)
                return;

            SleepTravelStatus? status;
            try
            {
                status = api.GetStatus();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 读取旅行状态失败，不自动继续旅行：{ex.Message}");
                return;
            }

            if (status is null
                || !ReferenceEquals(getCurrentSave(), ownedSave)
                || !string.Equals(status.TripId, ownedTripId, StringComparison.Ordinal)
                || !IsActivePhase(status.Phase)
                || !status.IsPaused)
            {
                return;
            }

            try
            {
                var result = api.ResumeTrip();
                if (result?.Ok != true)
                    Trace.WriteLine($"Sleep: 自动继续旅行失败：{result?.Code} {result?.Message}");
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 自动继续旅行异常：{ex.Message}");
            }
        }

        /// <summary>
        /// 在旅行手机的「其他软件」中注册/刷新 Sleep 的入口。所有参数由 Sleep 生成；本方法只负责
        /// 公开接口的注册、去重通知与 API 实例替换处理。
        /// </summary>
        public void RefreshPhoneApp(string description, string? badgeText, bool visible, Action openSettings)
        {
            var raw = ResolveRawApi();
            AttachEvents(raw);
            var api = raw is not null && eventProxy is not null && ReferenceEquals(eventProxy.Raw, raw)
                ? eventProxy
                : null;
            if (!ReferenceEquals(api, phoneAppApi))
            {
                if (phoneAppApi is not null && phoneAppRegistered)
                    UnregisterPhoneApp(phoneAppApi);
                phoneAppApi = api;
                phoneAppRaw = null;
                phoneAppRegistered = false;
                lastPhoneAppDescription = null;
                lastPhoneAppBadge = null;
                lastPhoneAppVisible = null;
            }

            if (api is null)
                return;

            if (phoneAppRaw is null)
            {
                phoneAppRaw = api.CreatePhoneApp(
                    SleepPhoneAppId,
                    "睡眠手环".Translate(),
                    SleepPhoneAppIcon,
                    "Zz",
                    "#5B6CCB",
                    100,
                    description,
                    badgeText,
                    visible,
                    openSettings);
                if (phoneAppRaw is null)
                {
                    LogPhoneAppFailure("创建", "旅行接口调用失败");
                    return;
                }
            }

            if (!api.UpdatePhoneApp(phoneAppRaw, description, badgeText, visible, openSettings))
            {
                LogPhoneAppFailure("更新", "旅行接口调用失败");
                return;
            }

            if (!phoneAppRegistered)
            {
                if (api.RegisterPhoneApp(phoneAppRaw))
                {
                    phoneAppRegistered = true;
                    MarkPhoneAppNotified(description, badgeText, visible);
                }
                else
                {
                    LogPhoneAppFailure("注册", "旅行接口调用失败");
                }
                return;
            }

            if (lastPhoneAppDescription == description
                && lastPhoneAppBadge == badgeText
                && lastPhoneAppVisible == visible)
                return;

            if (api.NotifyPhoneAppsChanged())
            {
                MarkPhoneAppNotified(description, badgeText, visible);
            }
            else
            {
                LogPhoneAppFailure("刷新", "旅行接口调用失败");
            }
        }

        public void Reset()
        {
            AttachEvents(null);
            if (phoneAppApi is not null && phoneAppRegistered)
                UnregisterPhoneApp(phoneAppApi);
            phoneAppApi = null;
            phoneAppRaw = null;
            phoneAppRegistered = false;
            lastPhoneAppDescription = null;
            lastPhoneAppBadge = null;
            lastPhoneAppVisible = null;
            ClearOwnership();
            lastPauseFailureLogUtc = DateTime.MinValue;
            lastPhoneAppFailureLogUtc = DateTime.MinValue;
        }

        private void AttachEvents(object? raw)
        {
            if (ReferenceEquals(raw, eventApiRaw) && (raw is null || eventProxy is not null))
                return;
            eventProxy?.Unsubscribe();
            eventProxy = null;
            eventApiRaw = raw;
            if (raw is null)
                return;
            try
            {
                eventProxy = TravelPetApiProxy.TryCreate(raw);
                eventProxy?.Subscribe(HandleApiChanged, HandleApiPaused);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 订阅旅行事件失败：{ex.Message}");
            }
        }

        private void HandleApiChanged() => RaiseChanged();
        private void HandleApiPaused(string reason) => RaiseChanged();

        private void RaiseChanged()
        {
            try
            {
                Changed?.Invoke();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 刷新旅行手机失败：{ex.Message}");
            }
        }

        private TravelPetApiProxy? GetCurrentApi()
        {
            var raw = ResolveRawApi();
            if (raw is null)
                return null;
            if (eventProxy is not null && ReferenceEquals(eventProxy.Raw, raw))
                return eventProxy;
            return TravelPetApiProxy.TryCreate(raw);
        }

        private object? ResolveRawApi()
        {
            try
            {
                return resolveApi();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 解析旅行接口失败：{ex.Message}");
                return null;
            }
        }

        private SleepTravelStatus? TryGetStatus()
        {
            var api = GetCurrentApi();
            if (api is null || !api.IsReady)
                return null;

            try
            {
                return api.GetStatus();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 读取旅行状态失败：{ex.Message}");
                return null;
            }
        }

        private void LogPauseFailure(string message)
        {
            var now = DateTime.UtcNow;
            if (now - lastPauseFailureLogUtc < FailureLogInterval)
                return;

            lastPauseFailureLogUtc = now;
            Trace.WriteLine($"Sleep: 暂停旅行失败，本 tick 暂不入睡：{message}");
        }

        private void ClearOwnership()
        {
            pausedBySleep = false;
            pausedTripId = null;
            pausedSave = null;
            CampQualityTier = 0;
            SleepHourFactor = 1.0;
        }

        private void DetectCampQuality(IReadOnlyDictionary<string, int>? tools)
        {
            if (tools is null)
                return;

            foreach (var (id, tier, factor) in TentQualities)
            {
                if (!tools.TryGetValue(id, out int count) || count <= 0 || tier <= CampQualityTier)
                    continue;
                CampQualityTier = tier;
                SleepHourFactor = factor;
            }
        }

        private void MarkPhoneAppNotified(string description, string? badgeText, bool visible)
        {
            lastPhoneAppDescription = description;
            lastPhoneAppBadge = badgeText;
            lastPhoneAppVisible = visible;
        }

        private void UnregisterPhoneApp(TravelPetApiProxy api)
        {
            try
            {
                api.UnregisterPhoneApp(SleepPhoneAppId);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Sleep: 注销睡眠手环失败：{ex.Message}");
            }
        }

        private void LogPhoneAppFailure(string action, Exception ex)
            => LogPhoneAppFailure(action, ex.Message);

        private void LogPhoneAppFailure(string action, string message)
        {
            var now = DateTime.UtcNow;
            if (now - lastPhoneAppFailureLogUtc < FailureLogInterval)
                return;

            lastPhoneAppFailureLogUtc = now;
            Trace.WriteLine($"Sleep: 睡眠手环{action}失败：{message}");
        }

        private static byte[]? LoadPhoneAppIcon()
        {
            try
            {
                using var stream = typeof(TravelPetIntegration).Assembly.GetManifestResourceStream(SleepPhoneAppIconResource);
                if (stream is null)
                    return null;
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private static bool IsActivePhase(SleepTravelPhase phase) =>
            phase is SleepTravelPhase.Travelling or SleepTravelPhase.Story;
    }
}
