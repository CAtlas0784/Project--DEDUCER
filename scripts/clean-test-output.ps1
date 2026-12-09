# Deletes what the tests regenerate and nothing else: report folders under output/reports (the PS handoff files stay),
# and the Unreal importer's bundles. Run it after a test session; both grow by several GB per full run.
$root = Split-Path $PSScriptRoot -Parent
Get-ChildItem (Join-Path $root 'output\reports') -Directory -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
Remove-Item (Join-Path $root 'unreal_poc\DeducerUe54Poc\Content\DeducerImport') -Recurse -Force -ErrorAction SilentlyContinue
"Free on C: {0:N1} GB" -f ((Get-PSDrive C).Free / 1GB)
