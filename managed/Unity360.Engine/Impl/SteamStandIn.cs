using System;

namespace Unity360.Engine
{
    // A stand-in Steam for Steamworks.NET (Cult of the Lamb's Unify Steam layer): SteamAPI_Init succeeds, the user
    // and pipe handles are 1 and every interface accessor returns a pointer that is not null, so
    // CSteamAPIContext.Init succeeds and the game's Steam calls stop throwing "Steamworks is not initialized".
    // The player owns the game and every DLC (the user's choice, 2026-12-04): BIsSubscribedApp, BIsDlcInstalled and
    // the like answer yes for any app id, so the DLC content unlocks as it does on the user's Steam account.
    // Every other flat call keeps the generated default (0 / false / null): no Steam user or friends, no stats or
    // achievements, no Steam Input controllers, no callbacks (the manual dispatch loop finds none each frame).
    // Game-server interfaces stay null (the game runs none).
    // Written from the generated stub signatures (Generated/Icalls.g.cs), so the names and types match.
    public static unsafe partial class Icalls
    {
        public static readonly IntPtr SteamInterface = (IntPtr)0x5EA0;
        public static global::System.Boolean Steamworks_NativeMethods__SteamAPI_Init() => true;
        public static global::System.Boolean Steamworks_NativeMethods__SteamAPI_IsSteamRunning() => true;
        public static global::System.Int32 Steamworks_NativeMethods__SteamAPI_GetHSteamUser() => 1;
        public static global::System.Int32 Steamworks_NativeMethods__SteamAPI_GetHSteamPipe() => 1;
        public static global::System.IntPtr Steamworks_NativeMethods__SteamInternal_CreateInterface(global::Steamworks.InteropHelp.UTF8StringHandle @ver) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__SteamInternal_FindOrCreateUserInterface(global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.InteropHelp.UTF8StringHandle @pszVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__SteamClient() => SteamInterface;
        public const uint CultAppId = 1313140;
        public static global::System.Boolean Steamworks_NativeMethods__ISteamApps_BIsSubscribed(global::System.IntPtr @instancePtr) => true;
        public static global::System.Boolean Steamworks_NativeMethods__ISteamApps_BIsSubscribedApp(global::System.IntPtr @instancePtr, global::Steamworks.AppId_t @appID) => true;
        public static global::System.Boolean Steamworks_NativeMethods__ISteamApps_BIsDlcInstalled(global::System.IntPtr @instancePtr, global::Steamworks.AppId_t @appID) => true;
        public static global::System.Boolean Steamworks_NativeMethods__ISteamApps_BIsAppInstalled(global::System.IntPtr @instancePtr, global::Steamworks.AppId_t @appID) => true;
        public static global::System.UInt32 Steamworks_NativeMethods__ISteamUtils_GetAppID(global::System.IntPtr @instancePtr) => CultAppId;
        public static global::System.Boolean Steamworks_NativeMethods__SteamAPI_RestartAppIfNecessary(global::Steamworks.AppId_t @unOwnAppID) => false;
        public static void Steamworks_NativeMethods__SteamAPI_ManualDispatch_Init() { }
        public static void Steamworks_NativeMethods__SteamAPI_ManualDispatch_RunFrame(global::Steamworks.HSteamPipe @hSteamPipe) { }
        public static global::System.Boolean Steamworks_NativeMethods__SteamAPI_ManualDispatch_GetNextCallback(global::Steamworks.HSteamPipe @hSteamPipe, global::System.IntPtr @pCallbackMsg) => false;
        public static void Steamworks_NativeMethods__SteamAPI_ManualDispatch_FreeLastCallback(global::Steamworks.HSteamPipe @hSteamPipe) { }
        public static void Steamworks_NativeMethods__ISteamClient_SetWarningMessageHook(global::System.IntPtr @instancePtr, global::Steamworks.SteamAPIWarningMessageHook_t @pFunction) { }
        public static global::System.Boolean Steamworks_NativeMethods__ISteamInput_Init(global::System.IntPtr @instancePtr, global::System.Boolean @bExplicitlyCallRunFrame) => false;
        public static global::System.Boolean Steamworks_NativeMethods__ISteamUtils_IsSteamRunningOnSteamDeck(global::System.IntPtr @instancePtr) => false;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamAppList(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamApps(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamController(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamFriends(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamGameSearch(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamuser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamGenericInterface(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamHTMLSurface(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamuser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamHTTP(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamuser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamInput(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamInventory(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamuser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamMatchmaking(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamMatchmakingServers(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamMusic(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamuser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamMusicRemote(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamuser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamNetworking(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamParentalSettings(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamuser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamParties(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamRemotePlay(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamRemoteStorage(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamuser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamScreenshots(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamuser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamUGC(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamUser(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamUserStats(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamUser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamUtils(global::System.IntPtr @instancePtr, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
        public static global::System.IntPtr Steamworks_NativeMethods__ISteamClient_GetISteamVideo(global::System.IntPtr @instancePtr, global::Steamworks.HSteamUser @hSteamuser, global::Steamworks.HSteamPipe @hSteamPipe, global::Steamworks.InteropHelp.UTF8StringHandle @pchVersion) => SteamInterface;
    }
}
