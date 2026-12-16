using MCPForUnity.Editor.Helpers;
using MCPForUnity.Editor.Services;
using MCPForUnity.Editor.Services.Transport;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 编辑器启动后把 MCP HTTP 桥接到已运行的 8081 服务。
/// Auto-Start 默认关闭，手动拉起 Python 服务后插件不会自动连接。
/// </summary>
[InitializeOnLoad]
static class UwbMcpConnectOnce
{
    const string SessionKey = "UwbMcpConnectOnce.Started";

    static UwbMcpConnectOnce()
    {
        if (Application.isBatchMode)
            return;
        if (SessionState.GetBool(SessionKey, false))
            return;

        SessionState.SetBool(SessionKey, true);
        EditorApplication.delayCall += Connect;
    }

    static async void Connect()
    {
        try
        {
            if (MCPServiceLocator.TransportManager.IsRunning(TransportMode.Http))
            {
                Debug.Log("[UwbMcpConnectOnce] already connected");
                return;
            }

            bool started = await MCPServiceLocator.Bridge.StartAsync();
            Debug.Log("[UwbMcpConnectOnce] connect=" + started);
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[UwbMcpConnectOnce] " + e.Message);
        }
    }
}
