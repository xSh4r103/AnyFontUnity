EXTERN g_afuWinHttpFns:QWORD
EXTERN AFU_EnsureWinHttpLoaded:PROC

.code

AFU_WinHttpSlowDispatch PROC
    push rax
    push rcx
    push rdx
    push r8
    push r9
    sub rsp, 20h
    call AFU_EnsureWinHttpLoaded
    add rsp, 20h
    pop r9
    pop r8
    pop rdx
    pop rcx
    pop rax
    lea r10, g_afuWinHttpFns
    mov rax, QWORD PTR [r10 + rax * 8]
    jmp rax
AFU_WinHttpSlowDispatch ENDP

AFU_WINHTTP_THUNK MACRO idx, name
PUBLIC AFU_Thunk_&name
AFU_Thunk_&name PROC
    lea r10, g_afuWinHttpFns
    mov rax, QWORD PTR [r10 + (idx) * 8]
    test rax, rax
    jz slow_&idx
    jmp rax
slow_&idx:
    mov eax, idx
    jmp AFU_WinHttpSlowDispatch
AFU_Thunk_&name ENDP
ENDM

AFU_WINHTTP_THUNK 0, DllCanUnloadNow
AFU_WINHTTP_THUNK 1, DllGetClassObject
AFU_WINHTTP_THUNK 2, Private1
AFU_WINHTTP_THUNK 3, SvchostPushServiceGlobals
AFU_WINHTTP_THUNK 4, WinHttpAddRequestHeaders
AFU_WINHTTP_THUNK 5, WinHttpAddRequestHeadersEx
AFU_WINHTTP_THUNK 6, WinHttpAutoProxySvcMain
AFU_WINHTTP_THUNK 7, WinHttpCheckPlatform
AFU_WINHTTP_THUNK 8, WinHttpCloseHandle
AFU_WINHTTP_THUNK 9, WinHttpConnect
AFU_WINHTTP_THUNK 10, WinHttpConnectionDeletePolicyEntries
AFU_WINHTTP_THUNK 11, WinHttpConnectionDeletePolicyEntriesByAppSid
AFU_WINHTTP_THUNK 12, WinHttpConnectionDeleteProxyInfo
AFU_WINHTTP_THUNK 13, WinHttpConnectionFreeNameList
AFU_WINHTTP_THUNK 14, WinHttpConnectionFreeProxyInfo
AFU_WINHTTP_THUNK 15, WinHttpConnectionFreeProxyList
AFU_WINHTTP_THUNK 16, WinHttpConnectionGetNameList
AFU_WINHTTP_THUNK 17, WinHttpConnectionGetProxyInfo
AFU_WINHTTP_THUNK 18, WinHttpConnectionGetProxyList
AFU_WINHTTP_THUNK 19, WinHttpConnectionOnlyConvert
AFU_WINHTTP_THUNK 20, WinHttpConnectionOnlyReceive
AFU_WINHTTP_THUNK 21, WinHttpConnectionOnlySend
AFU_WINHTTP_THUNK 22, WinHttpConnectionSetPolicyEntries
AFU_WINHTTP_THUNK 23, WinHttpConnectionSetProxyInfo
AFU_WINHTTP_THUNK 24, WinHttpConnectionUpdateIfIndexTable
AFU_WINHTTP_THUNK 25, WinHttpCrackUrl
AFU_WINHTTP_THUNK 26, WinHttpCreateProxyList
AFU_WINHTTP_THUNK 27, WinHttpCreateProxyManager
AFU_WINHTTP_THUNK 28, WinHttpCreateProxyResolver
AFU_WINHTTP_THUNK 29, WinHttpCreateProxyResult
AFU_WINHTTP_THUNK 30, WinHttpCreateUiCompatibleProxyString
AFU_WINHTTP_THUNK 31, WinHttpCreateUrl
AFU_WINHTTP_THUNK 32, WinHttpDetectAutoProxyConfigUrl
AFU_WINHTTP_THUNK 33, WinHttpFreeProxyResult
AFU_WINHTTP_THUNK 34, WinHttpFreeProxyResultEx
AFU_WINHTTP_THUNK 35, WinHttpFreeProxySettings
AFU_WINHTTP_THUNK 36, WinHttpFreeProxySettingsEx
AFU_WINHTTP_THUNK 37, WinHttpFreeQueryConnectionGroupResult
AFU_WINHTTP_THUNK 38, WinHttpGetDefaultProxyConfiguration
AFU_WINHTTP_THUNK 39, WinHttpGetIEProxyConfigForCurrentUser
AFU_WINHTTP_THUNK 40, WinHttpGetProxyForUrl
AFU_WINHTTP_THUNK 41, WinHttpGetProxyForUrlEx
AFU_WINHTTP_THUNK 42, WinHttpGetProxyForUrlEx2
AFU_WINHTTP_THUNK 43, WinHttpGetProxyForUrlHvsi
AFU_WINHTTP_THUNK 44, WinHttpGetProxyResult
AFU_WINHTTP_THUNK 45, WinHttpGetProxyResultEx
AFU_WINHTTP_THUNK 46, WinHttpGetProxySettingsEx
AFU_WINHTTP_THUNK 47, WinHttpGetProxySettingsResultEx
AFU_WINHTTP_THUNK 48, WinHttpGetProxySettingsVersion
AFU_WINHTTP_THUNK 49, WinHttpGetTunnelSocket
AFU_WINHTTP_THUNK 50, WinHttpOpen
AFU_WINHTTP_THUNK 51, WinHttpOpenRequest
AFU_WINHTTP_THUNK 52, WinHttpPacJsWorkerMain
AFU_WINHTTP_THUNK 53, WinHttpProbeConnectivity
AFU_WINHTTP_THUNK 54, WinHttpProtocolCompleteUpgrade
AFU_WINHTTP_THUNK 55, WinHttpProtocolReceive
AFU_WINHTTP_THUNK 56, WinHttpProtocolSend
AFU_WINHTTP_THUNK 57, WinHttpQueryAuthSchemes
AFU_WINHTTP_THUNK 58, WinHttpQueryConnectionGroup
AFU_WINHTTP_THUNK 59, WinHttpQueryDataAvailable
AFU_WINHTTP_THUNK 60, WinHttpQueryHeaders
AFU_WINHTTP_THUNK 61, WinHttpQueryHeadersEx
AFU_WINHTTP_THUNK 62, WinHttpQueryOption
AFU_WINHTTP_THUNK 63, WinHttpReadData
AFU_WINHTTP_THUNK 64, WinHttpReadDataEx
AFU_WINHTTP_THUNK 65, WinHttpReadProxySettings
AFU_WINHTTP_THUNK 66, WinHttpReadProxySettingsHvsi
AFU_WINHTTP_THUNK 67, WinHttpReceiveResponse
AFU_WINHTTP_THUNK 68, WinHttpRefreshProxySettings
AFU_WINHTTP_THUNK 69, WinHttpRegisterProxyChangeNotification
AFU_WINHTTP_THUNK 70, WinHttpResetAutoProxy
AFU_WINHTTP_THUNK 71, WinHttpResolverGetProxyForUrl
AFU_WINHTTP_THUNK 72, WinHttpSaveProxyCredentials
AFU_WINHTTP_THUNK 73, WinHttpSendRequest
AFU_WINHTTP_THUNK 74, WinHttpSetCredentials
AFU_WINHTTP_THUNK 75, WinHttpSetDefaultProxyConfiguration
AFU_WINHTTP_THUNK 76, WinHttpSetOption
AFU_WINHTTP_THUNK 77, WinHttpSetProxySettingsPerUser
AFU_WINHTTP_THUNK 78, WinHttpSetSecureLegacyServersAppCompat
AFU_WINHTTP_THUNK 79, WinHttpSetStatusCallback
AFU_WINHTTP_THUNK 80, WinHttpSetTimeouts
AFU_WINHTTP_THUNK 81, WinHttpTimeFromSystemTime
AFU_WINHTTP_THUNK 82, WinHttpTimeToSystemTime
AFU_WINHTTP_THUNK 83, WinHttpUnregisterProxyChangeNotification
AFU_WINHTTP_THUNK 84, WinHttpWebSocketClose
AFU_WINHTTP_THUNK 85, WinHttpWebSocketCompleteUpgrade
AFU_WINHTTP_THUNK 86, WinHttpWebSocketQueryCloseStatus
AFU_WINHTTP_THUNK 87, WinHttpWebSocketReceive
AFU_WINHTTP_THUNK 88, WinHttpWebSocketSend
AFU_WINHTTP_THUNK 89, WinHttpWebSocketShutdown
AFU_WINHTTP_THUNK 90, WinHttpWriteData
AFU_WINHTTP_THUNK 91, WinHttpWriteProxySettings

END
