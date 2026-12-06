# DeducerUe54Poc — Live UE 5.4 Validation Instructions

This Unreal Engine 5.4 project is pre-configured with `PythonScriptPlugin`, `EditorScriptingUtilities`, `GLTFImporter`, `Interchange`, and `MovieRenderPipeline`.

## When UE 5.4 Is Installed on This Machine
1. Set `DEDUCER_UE54_DIR` (for example `C:\Program Files\Epic Games\UE_5.4`) or configure `UnrealEnginePath` in DEDUCER Settings.
2. Execute headless import & render against any exported `UnrealSceneManifest.json`:
   ```powershell
   & "$env:DEDUCER_UE54_DIR\Engine\Binaries\Win64\UnrealEditor-Cmd.exe" `
     "c:\Users\Phitchayut\Desktop\Project--DEDUCER\unreal_poc\DeducerUe54Poc\DeducerUe54Poc.uproject" `
     "-ExecutePythonScript=c:\Users\Phitchayut\Desktop\Project--DEDUCER\scripts\ue54_scene_importer.py `"<path-to-UnrealSceneManifest.json>`"" `
     -unattended -nop4 -nosplash
   ```
3. Inspect the generated `ue54_capture_report.json` and PNGs in the bundle output directory.
