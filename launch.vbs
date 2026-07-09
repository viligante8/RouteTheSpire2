' STS2 Map Path Overlay — silent launcher (no console windows)
' Starts the tray app; the tray app manages the engine process itself.
Dim sh, dir
Set sh = CreateObject("WScript.Shell")
dir = Left(WScript.ScriptFullName, InStrRev(WScript.ScriptFullName, "\") - 1)
sh.Run "powershell -ExecutionPolicy Bypass -WindowStyle Hidden -File """ & dir & "\render.ps1""", 0, False
