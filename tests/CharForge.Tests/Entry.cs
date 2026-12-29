using System.Reflection;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using TestTheSpire;

namespace CharForge.Tests;

[ModInitializer("Init")]
public static class Entry
{
    public static void Init()
    {
        CombatTestBootstrap.Initialize(Assembly.GetExecutingAssembly(), new CombatTestOptions
        {
            LogPrefix = "charforge_test",
            ZeroActionBehavior = ZeroActionTestBehavior.EnqueueCleanupNoOp
        });
        Log.Info("[charforge_test] Mod initialized");
    }
}
