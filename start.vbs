Option Explicit

Dim fso, shell, root, releaseExe, debugExe, appExe
Set fso = CreateObject("Scripting.FileSystemObject")
Set shell = CreateObject("WScript.Shell")

root = fso.GetParentFolderName(WScript.ScriptFullName)
releaseExe = fso.BuildPath(root, "src\PandaBench.App\bin\Release\net10.0-windows\PandaBench.App.exe")
debugExe = fso.BuildPath(root, "src\PandaBench.App\bin\Debug\net10.0-windows\PandaBench.App.exe")

If fso.FileExists(releaseExe) Then
    appExe = releaseExe
ElseIf fso.FileExists(debugExe) Then
    appExe = debugExe
Else
    MsgBox "Keine gebaute PandaBench.App.exe gefunden." & vbCrLf & vbCrLf & _
           "Bitte zuerst setup.bat ausfuehren.", _
           vbExclamation, "PandaBench"
    WScript.Quit 1
End If

shell.CurrentDirectory = root
shell.Run """" & appExe & """", 1, False
WScript.Quit 0
