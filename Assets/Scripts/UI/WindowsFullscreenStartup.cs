#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
using UnityEngine;

internal static class WindowsFullscreenStartup
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void StartFullscreen()
    {
        Screen.fullScreenMode = FullScreenMode.FullScreenWindow;
    }
}
#endif
