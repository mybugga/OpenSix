; Generated list of jump stubs: each export continues in the real system DLL (g_real, filled by proxy.cpp).
EXTERN g_real:QWORD
.code
Proxy_DirectInput8Create PROC
    jmp QWORD PTR [g_real + 0]
Proxy_DirectInput8Create ENDP
Proxy_DllCanUnloadNow PROC
    jmp QWORD PTR [g_real + 8]
Proxy_DllCanUnloadNow ENDP
Proxy_DllGetClassObject PROC
    jmp QWORD PTR [g_real + 16]
Proxy_DllGetClassObject ENDP
Proxy_DllRegisterServer PROC
    jmp QWORD PTR [g_real + 24]
Proxy_DllRegisterServer ENDP
Proxy_DllUnregisterServer PROC
    jmp QWORD PTR [g_real + 32]
Proxy_DllUnregisterServer ENDP
Proxy_GetdfDIJoystick PROC
    jmp QWORD PTR [g_real + 40]
Proxy_GetdfDIJoystick ENDP
END
