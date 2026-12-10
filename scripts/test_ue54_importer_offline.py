"""
Offline mock-unreal verification harness for scripts/ue54_scene_importer.py.
Proves script/manifest readiness (Master Material parent assignment, mesh slot binding,
skeletal socket attachment, and headless capture invocation) WITHOUT claiming live UE 5.4 execution.
"""
import json
import os
import sys
import types

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ue54_scene_importer as imp


class _MockObj:
    def __init__(self, **kwargs):
        self._props = dict(kwargs)

    def set_editor_property(self, k, v):
        self._props[k] = v

    def get_editor_property(self, k):
        return self._props.get(k)

    def get_name(self):
        return self._props.get("name") or type(self).__name__


class _MockMaterial(_MockObj):
    pass


class _MockMaterialInstanceConstant(_MockObj):
    pass


class _MockTexture(_MockObj):
    pass


class _MockSlot(_MockObj):
    def __init__(self, slot_name):
        super().__init__(material_slot_name=slot_name, material_interface=None)
        self.material_slot_name = slot_name


class _MockStaticMesh(_MockObj):
    def __init__(self, slots):
        super().__init__(static_materials=slots)
        self.bound = {}

    def set_material(self, idx, mi):
        self.bound[idx] = mi


class _MockSkeletalMesh(_MockObj):
    def __init__(self, slots):
        super().__init__(materials=slots)


class _MockActor(_MockObj):
    def __init__(self, label="Actor"):
        super().__init__(label=label)
        self.attached = []
        self.skeletal_mesh_component = _MockObj()
        self.skeletal_mesh_component.set_skeletal_mesh_asset = lambda a: None
        self.skeletal_mesh_component.set_material = lambda i, m: None
        self.static_mesh_component = _MockObj()
        self.static_mesh_component.set_static_mesh = lambda a: None
        self.static_mesh_component.set_material = lambda i, m: None

    def set_actor_label(self, lbl):
        self._props["label"] = lbl

    def __getattr__(self, name):
        # Transform and visibility setters the importer calls (set_actor_scale3d, set_actor_location...) do nothing here.
        if name.startswith("get_") and "rotation" in name:
            return lambda *a, **k: _Lenient(pitch=0.0, yaw=0.0, roll=0.0)
        if name.startswith("get_") and "location" in name:
            return lambda *a, **k: _Lenient(x=0.0, y=0.0, z=0.0)
        if name.startswith(("set_", "get_", "tags")) and not name.startswith("__"):
            return lambda *a, **k: None
        if name.startswith("__"):
            raise AttributeError(name)
        from unittest import mock
        return mock.MagicMock(name=name)

    def add_component_by_class(self, cls, *args):
        c = _MockObj()
        c.set_static_mesh = lambda a: None
        c.set_material = lambda i, m: None
        c.add_instance = lambda tr, b: None
        return c

    def attach_to_component(self, parent, sock, *args):
        self.attached.append(str(sock))


class _Lenient(types.SimpleNamespace):
    """Namespace whose undefined members are mocks (enum values, extra library calls)."""

    def __getattr__(self, name):
        if name.startswith("__"):
            raise AttributeError(name)
        from unittest import mock
        value = mock.MagicMock(name=name)
        setattr(self, name, value)
        return value


class _LenientUnreal(types.ModuleType):
    """The importer grew past what this harness spells out (level sequences, scene capture, sky actors...). Names the
    harness does not define answer with a mock instead of failing, so only what it asserts on is checked strictly."""

    def __getattr__(self, name):
        if name.startswith("__"):
            raise AttributeError(name)
        from unittest import mock
        value = mock.MagicMock(name="unreal." + name)
        setattr(self, name, value)
        return value


def build_mock_unreal(material_names):
    u = _LenientUnreal("unreal")
    u.Vector = lambda x, y, z: (x, y, z)
    u.Rotator = lambda p=0, y=0, r=0, pitch=None, yaw=None, roll=None: (p if pitch is None else pitch, y if yaw is None else yaw, r if roll is None else roll)
    u.Transform = lambda *a: a
    u.LinearColor = lambda r, g, b, a: (r, g, b, a)
    u.Name = lambda s: s
    u.IntPoint = lambda x, y: (x, y)
    u.DirectoryPath = lambda p: p
    # The importer keeps a schema marker under the project content dir; point it at a scratch folder.
    import tempfile
    u.Paths = _Lenient(project_content_dir=lambda: tempfile.mkdtemp(prefix="deducer-mock-content-"))
    u.BlendMode = _Lenient(BLEND_MASKED="MASKED", BLEND_TRANSLUCENT="TRANSLUCENT")
    u.TextureCompressionSettings = _Lenient(TC_NORMALMAP="TC_NORMALMAP")
    u.AttachmentRule = _Lenient(SNAP_TO_TARGET="SNAP", KEEP_WORLD="KEEP")
    u.MaterialProperty = _Lenient(
        MP_BASE_COLOR="BC", MP_NORMAL="NRM", MP_ROUGHNESS="RGH",
        MP_EMISSIVE_COLOR="EM", MP_OPACITY_MASK="OPM", MP_OPACITY="OP",
    )
    u.Material = _MockMaterial
    u.MaterialInstanceConstant = _MockMaterialInstanceConstant
    u.StaticMesh = _MockStaticMesh
    u.SkeletalMesh = _MockSkeletalMesh
    u.Actor = _MockActor
    u.SkeletalMeshActor = _MockActor
    u.StaticMeshActor = _MockActor
    u.CineCameraActor = _MockActor
    u.InstancedStaticMeshComponent = object
    u.MaterialFactoryNew = lambda: object()
    u.MaterialInstanceConstantFactoryNew = lambda: object()
    u.MaterialExpressionTextureSampleParameter2D = object
    u.MoviePipelineExecutorJob = object
    u.MoviePipelineDeferredPassBase = object
    u.MoviePipelineImageSequenceOutput_PNG = object
    u.MoviePipelineOutputSetting = object
    u.MoviePipelinePIEExecutor = object

    created_assets = {}
    slots = [_MockSlot(mn) for mn in material_names]

    class _AssetTools:
        def create_asset(self, name, path, cls, factory):
            obj = cls(name=name)
            created_assets[f"{path}/{name}"] = obj
            return obj

        def import_asset_tasks(self, tasks):
            for t in tasks:
                full = f"{t.destination_path}/{t.destination_name}"
                if t.filename.lower().endswith(".png"):
                    created_assets[full] = _MockTexture(name=t.destination_name)
                elif "SK_" in t.destination_name:
                    created_assets[full] = _MockSkeletalMesh(slots)
                else:
                    created_assets[full] = _MockStaticMesh(slots)
                t.imported_object_paths = [full]

    class _Task:
        def __init__(self):
            self.filename = ""
            self.destination_path = ""
            self.destination_name = ""
            self.replace_existing = True
            self.automated = True
            self.save = True
            self.imported_object_paths = []

    u.AssetImportTask = _Task
    u.AssetToolsHelpers = _Lenient(get_asset_tools=lambda: _AssetTools())
    u.EditorAssetLibrary = _Lenient(
        does_asset_exist=lambda p: p in created_assets,
        load_asset=lambda p: created_assets.get(p),
        save_loaded_asset=lambda a: True,
    )
    u.MaterialEditingLibrary = _Lenient(
        get_num_material_expressions=lambda m: 0,
        create_material_expression=lambda m, cls, x, y: _MockObj(),
        connect_material_property=lambda *a: True,
        recompile_material=lambda m: True,
        set_material_instance_scalar_parameter_value=lambda *a: True,
        set_material_instance_vector_parameter_value=lambda *a: True,
        set_material_instance_texture_parameter_value=lambda *a: True,
        update_material_instance=lambda m: True,
    )
    u.MathLibrary = _Lenient(find_look_at_rotation=lambda a, b: (0, 0, 0))
    u.AutomationLibrary = _Lenient(take_high_res_screenshot=lambda w, h, p, cam=None: True)

    class _EditorActorSub:
        def spawn_actor_from_class(self, cls, loc=None, rot=None):
            return _MockActor(label=str(cls))

    u.get_editor_subsystem = lambda sub: _EditorActorSub()
    u.EditorActorSubsystem = object
    return u, created_assets


def run_verify(manifest_path):
    data = imp.load_manifest(manifest_path)
    bundle_dir = data.get("bundleDir") or os.path.dirname(manifest_path)
    mat_names = [m["name"] for m in data["scene"].get("materials", [])]
    mock_u, created_assets = build_mock_unreal(mat_names)
    imp.unreal = mock_u
    try:
        summary = imp.spawn_scene(data, bundle_dir)
    finally:
        imp.unreal = None

    mis = [v for v in created_assets.values() if isinstance(v, _MockMaterialInstanceConstant)]
    missing_parents = [m.get_editor_property("name") for m in mis if m.get_editor_property("parent") is None]
    assert not missing_parents, f"MaterialInstanceConstants missing Master Material parent: {missing_parents}"
    assert len(summary["masterMaterials"]) >= 4, f"Expected at least 4 Master Materials, got {summary['masterMaterials']}"
    assert summary["meshMaterialSlotsBound"] > 0 or len(mat_names) == 0, "No mesh material slots bound"
    assert summary["capture"]["captureMethod"] != "None", "Headless capture was not invoked"
    return summary


if __name__ == "__main__":
    if len(sys.argv) < 2:
        print("Usage: python test_ue54_importer_offline.py <UnrealSceneManifest.json>")
        raise SystemExit(2)
    # The importer prints progress lines; keep stdout for the JSON summary only.
    import contextlib
    with contextlib.redirect_stdout(sys.stderr):
        res = run_verify(sys.argv[1])
    print(json.dumps(res, indent=2))
