using System;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;

namespace CharForge;

/// <summary>模组入口。Initialize 必须 public static、无参、无返回值。</summary>
[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    public static void Initialize()
    {
        try
        {
            Log.Init();
            Log.Info($"载入 {ModInfo.Name} v{ModInfo.Version}（id={ModInfo.Id}）");
        }
        catch
        {
        }

        try
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("未处理异常：" + e.ExceptionObject);
            TaskScheduler.UnobservedTaskException += (_, e) => Log.Error("未观察任务异常：" + e.Exception);
        }
        catch
        {
        }

        try
        {
            var harmony = new Harmony(ModInfo.Id);
            int patched = 0, failed = 0;
            foreach (var type in AccessTools.GetTypesFromAssembly(typeof(ModEntry).Assembly))
            {
                if (type == null || type.IsInterface || (type.IsAbstract && !type.IsSealed)) continue;
                try
                {
                    var result = harmony.CreateClassProcessor(type)?.Patch();
                    if (result != null) patched += result.Count;
                }
                catch (Exception e)
                {
                    failed++;
                    Log.Warn($"补丁类 {type.Name} 挂载失败：{e.GetType().Name}: {e.Message}");
                }
            }
            Log.Info($"补丁完成：成功 {patched}，失败 {failed}");
        }
        catch (Exception e)
        {
            Log.Error("Harmony 初始化失败：" + e);
        }
    }
}
