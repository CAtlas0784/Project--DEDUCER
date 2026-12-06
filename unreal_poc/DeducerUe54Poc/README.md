# DEDUCER UE 5.4 PoC Project (`DeducerUe54Poc`)

Isolated Unreal Engine 5.4 project used by `UnrealRendererBackend` for importing `deducer.ue54.bundle.v2` manifests (`UnrealSceneManifest.json` + GLB/PNG assets) via `scripts/ue54_scene_importer.py`.

## Headless Execution Command (when UE 5.4 is installed)
```powershell
"C:\Program Files\Epic Games\UE_5.4\Engine\Binaries\Win64\UnrealEditor-Cmd.exe" `
  "unreal_poc\DeducerUe54Poc\DeducerUe54Poc.uproject" `
  -ExecutePythonScript="path\to\reconstruct_in_ue54.py" `
  -unattended -nop4 -nosplash -NullRHI
```
*(Omit `-NullRHI` when capturing GPU viewport screenshots.)*
