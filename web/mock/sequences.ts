import type { Key, Sequence } from '../src/lib/api.ts'
import { clipPath } from './rig.ts'

const keys = (...list: [number, number, string?][]): Key[] => list.map(([t, v, interp = 'cubic']) => ({ t, v, interp }))
const body = 'Mock/Char/SK_Demo_Body.uasset'
const animation = { type: 'animation', rawType: 'MovieSceneSkeletalAnimationTrack', name: 'Animation' }
const transform = { type: 'transform', rawType: 'MovieScene3DTransformTrack', name: 'Transform' }

export const sequences: Record<string, Sequence> = {
  'Mock/Seq/LS_Demo_Main.uasset': {
    path: 'Mock/Seq/LS_Demo_Main.uasset', name: 'LS_Demo_Main', fps: 30, start: 0, end: 8,
    bindings: [
      { id: 'hero', name: 'Hero', kind: 'actor', model: body },
      { id: 'prop', name: 'Prop', kind: 'spawnable', model: 'Mock/Prop/SM_Demo_Prop.uasset' },
      { id: 'lost', name: 'Lost actor', kind: 'actor', model: null, missing: true },
      { id: 'camA', name: 'Camera A', kind: 'camera' }, { id: 'camB', name: 'Camera B', kind: 'camera' },
    ],
    tracks: [
      { id: 't1', binding: 'hero', ...animation, sections: [{ start: 0, end: 4, anim: clipPath('AN_Demo_Walk') }, { start: 4, end: 8, anim: clipPath('AN_Demo_Wave'), playRate: 1.5 }] },
      // Raw Unreal values: centimetres and degrees. The mock body faces Unreal +Y.
      { id: 't2', binding: 'hero', ...transform, sections: [{ start: 0, end: 8, channels: {
        'Location.X': keys([0, -200], [4, 0], [8, 0]), 'Location.Y': keys([0, 0]), 'Location.Z': keys([0, 0]),
        'Rotation.Z': keys([0, -90, 'linear'], [4, -90, 'linear'], [5, 0, 'linear']) } }] },
      // Baked values: metres and a quaternion.
      { id: 't3', binding: 'prop', ...transform, sections: [{ start: 0, end: 8, channels: {
        tx: keys([0, 1.5]), ty: keys([0, 0], [4, 1], [8, 0]), tz: keys([0, -1]), qx: keys([0, 0]), qy: keys([0, 0]), qz: keys([0, 0]), qw: keys([0, 1]) } }] },
      { id: 't4', binding: 'prop', type: 'visibility', rawType: 'MovieSceneVisibilityTrack', name: 'Visibility', sections: [{ start: 0, end: 8, channels: { visible: keys([0, 1, 'constant'], [3, 0, 'constant'], [4, 1, 'constant']) } }] },
      { id: 't5', binding: 'camA', ...transform, sections: [{ start: 0, end: 8, channels: { 'Location.X': keys([0, -100], [8, 100]), 'Location.Y': keys([0, 420]), 'Location.Z': keys([0, 140]), 'Rotation.Z': keys([0, -90]) } }] },
      { id: 't6', binding: 'camB', ...transform, sections: [{ start: 0, end: 8, channels: { 'Location.X': keys([0, 0]), 'Location.Y': keys([0, 130]), 'Location.Z': keys([0, 160]), 'Rotation.Z': keys([0, -90]) } }] },
      { id: 't7', binding: 'camA', type: 'float', rawType: 'MovieSceneFloatTrack', name: 'FieldOfView', sections: [{ start: 0, end: 8, channels: { value: keys([0, 70], [4, 50]) } }] },
      { id: 't8', type: 'cameraCut', rawType: 'MovieSceneCameraCutTrack', name: 'Camera Cuts', sections: [{ start: 0, end: 5, binding: 'camA' }, { start: 5, end: 8, binding: 'camB' }] },
      { id: 't9', type: 'shot', rawType: 'MovieSceneCinematicShotTrack', name: 'Shots', sections: [{ start: 2, end: 6, sequence: 'Mock/Seq/LS_Demo_Shot.uasset' }] },
      { id: 't10', type: 'other', rawType: 'MovieSceneAudioTrack', name: 'Audio', sections: [{ start: 1, end: 7 }] },
    ],
    missing: [{ path: 'Mock/Locked/SK_Villain', reason: 'locked' }, { path: 'Mock/Anim/AN_Gone', reason: 'notFound' }],
  },
  'Mock/Seq/LS_Demo_Shot.uasset': {
    path: 'Mock/Seq/LS_Demo_Shot.uasset', name: 'LS_Demo_Shot', fps: 30, start: 0, end: 4,
    bindings: [{ id: 'extra', name: 'Extra', kind: 'actor', model: body }],
    tracks: [
      { id: 's1', binding: 'extra', ...animation, sections: [{ start: 0, end: 4, anim: clipPath('AN_Demo_Wave') }] },
      { id: 's2', binding: 'extra', ...transform, sections: [{ start: 0, end: 4, channels: { 'Location.X': keys([0, -120]), 'Location.Y': keys([0, -80]), 'Location.Z': keys([0, 0]) } }] },
    ],
    missing: [],
  },
}
