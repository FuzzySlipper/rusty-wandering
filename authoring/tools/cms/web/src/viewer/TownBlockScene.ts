import { BlockPlacementEditor, BlockSceneHost } from '@asset-studio/viewer-block';
import * as THREE from 'three';
import { BLOCK_METRES, type BlockLayer, type KitEntry, type TownBlock, type TownInterior } from '../townBlocks';
import {
  BLOCK_LAYERS,
  blockOverlays,
  blockPlacements,
  editConstraints,
  interiorOverlays,
  interiorPlacements,
  type BlockLook,
  type GeneratedPieces,
} from './townBlockAdapter';

const BACKGROUND = '#1a211c';
/** How far the camera stands off, in block widths, so the whole block and a pier over the water stay in view. */
const CAMERA_REACH = 1.95;
const CAMERA_DIRECTION = new THREE.Vector3(0.55, 0.85, 1.05).normalize();
/** Where the camera looks at an interior from: before the building, a little to one side and above, as a customer would. */
const INTERIOR_EYE = new THREE.Vector3(2.4, 2.6, 7.5);
const INTERIOR_TARGET = new THREE.Vector3(0, 1.2, 0);
/** The front of a market stall, which INTERIOR_EYE is placed for. */
const FRONT_REACH = 2.7;
/**
 * Light added to the shared host's own (hemisphere 0.9, sun 1.15) to bring it to what the kit was judged under here:
 * hemisphere 1.5 and a sun of 2 from the south-west.
 */
const FILL = { sky: 0xf2eee5, ground: 0x39443c, hemisphere: 0.6, sun: 0.85, from: new THREE.Vector3(-20, 40, 30) };

/** What the page hears from the editor: an element picked, and one moved to a point and yaw on the block. */
export interface BlockEditing {
  onSelect: (id: string | null) => void;
  onMove: (id: string, at: [number, number], yaw: number) => void;
}

export interface TownBlockSceneHandle {
  show: (block: TownBlock, look?: BlockLook, generated?: readonly GeneratedPieces[]) => Promise<void>;
  showInterior: (interior: TownInterior, building: string) => Promise<void>;
  setLayers: (layers: Record<BlockLayer, boolean>) => void;
  /** Turns editing on (picking selects and the gizmo moves, on the validator's snap) or off. */
  setEditing: (editing: BlockEditing | null) => void;
  select: (id: string | null) => void;
  dispose: () => void;
}

/**
 * The town block view on @asset-studio/viewer-block (#11401, #11517): one host kept across blocks, so flicking from block
 * to block only swaps its placements and overlays, and a placement editor over it for the block being edited.
 */
export function mountTownBlocks(container: HTMLElement, kit: Record<string, KitEntry>, interiors: TownInterior[] = []): TownBlockSceneHandle {
  let editing: BlockEditing | null = null;
  let selected: string | null = null;
  const host = new BlockSceneHost(container, {
    background: BACKGROUND,
    layers: BLOCK_LAYERS,
    onPick: hit => {
      if (!editing) return;
      select(hit && editor.attach(hit.id) ? hit.id : null);
      editing.onSelect(selected);
    },
  });
  host.scene.add(new THREE.HemisphereLight(FILL.sky, FILL.ground, FILL.hemisphere));
  const sun = new THREE.DirectionalLight(0xffffff, FILL.sun);
  sun.position.copy(FILL.from);
  host.scene.add(sun);

  const editor = new BlockPlacementEditor<TownBlock>({
    host,
    readOnly: true,
    onCommitTransform: commit => editing?.onMove(commit.id, [commit.position[0], commit.position[2]], commit.yawDeg),
  });

  const select = (id: string | null) => {
    selected = id;
    host.selectPlacement(id);
    if (!id || !editing || !editor.attach(id)) editor.detach();
  };

  let framed = '';
  const frame = (key: string, place: () => void) => {
    if (framed === key) return;
    framed = key;
    place();
    host.controls.update();
  };

  const show = async (block: TownBlock, look: BlockLook = {}, generated: readonly GeneratedPieces[] = []) => {
    const [wide, deep] = block.size ?? [1, 1];
    frame(`${wide}x${deep}`, () => {
      const centre = new THREE.Vector3((wide * BLOCK_METRES) / 2, 0, (deep * BLOCK_METRES) / 2);
      host.camera.position.copy(centre).addScaledVector(CAMERA_DIRECTION, Math.max(wide, deep) * BLOCK_METRES * CAMERA_REACH);
      host.controls.target.copy(centre);
    });
    editor.detach();
    editor.setConstraints(editConstraints(block));
    // The host clears the scene as it starts: overlays go in after, while the meshes load.
    const loading = host.showPlacements(blockPlacements(block, kit, interiors, look, generated), { preserveCamera: true });
    for (const { layer, object } of blockOverlays(block, kit, look)) host.addOverlay(object, layer);
    await loading;
    if (selected && host.getPlacementObject(selected)) select(selected);
    else selected = null;
  };

  const showInterior = async (interior: TownInterior, building: string) => {
    frame(`interior/${building}`, () => {
      // A deeper building's front stands further out: the camera keeps the same distance from it.
      const front = kit[building]?.bounds?.max[2] ?? 0;
      host.camera.position.copy(INTERIOR_EYE).add(new THREE.Vector3(0, 0, Math.max(0, front - FRONT_REACH)));
      host.controls.target.copy(INTERIOR_TARGET);
    });
    editor.detach();
    selected = null;
    const loading = host.showPlacements(interiorPlacements(interior, building, kit), { preserveCamera: true });
    for (const { layer, object } of interiorOverlays(building, kit)) host.addOverlay(object, layer);
    await loading;
  };

  return {
    show,
    showInterior,
    setLayers: layers => host.setLayers(layers),
    setEditing(next) {
      editing = next;
      editor.setReadOnly(!next, 'Turn on editing to move pieces');
      if (!next) select(null);
    },
    select,
    dispose() {
      editor.dispose();
      host.dispose();
    },
  };
}
