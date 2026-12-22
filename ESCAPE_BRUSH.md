# Escape Brush — prototype 0.1

This branch extends Open Brush rather than replacing its brushes, shaders, selection tool or mixed-reality renderer. The original main branch is unchanged.

## Usage (after a successful Android build)
- Draw as usual. Select a group of strokes with the original selection tool.
- The prototype contextual menu provides name, grabbable, physics, hitbox, gravity, visibility, event rules and animation recording.
- Use Test escape room beside the Admin Panel. The stock editing input is intercepted during the test, with no camera recenter, scene reload or teleport. Stop escape room restores the initial visual state.
- Unconfigured strokes receive static capsule colliders during the test. Only interactive or dynamic groups receive a rigidbody.
- A successful normal sketch save writes a local .tilt.escape.json sidecar. Keep the two files together. This does not yet embed the rules inside the .tilt container.

## Limitations
- Source-only prototype: not yet compiled with Unity or tested on a headset.
- Contextual UI is a world-space overlay adjacent to the existing Admin Panel; it is not yet a native prefab button.
- Hitboxes approximate the control-point path and brush width; particle, ribbon and complex volumetric brushes require visual/physical validation. Large drawings may need collider optimization.
- Currently supports selected strokes; imported model widgets are not yet wired to these properties.
- Object names use a simple in-VR alphabet keyboard. Event actions currently include hide, show, animate and complete.
- Sidecar persistence uses stroke indices plus a signature; test save/load, duplication, undo/redo, and selection changes before relying on it.
- Spatial anchors, sharing, UI localization, sound actions and more complex conditions are not implemented.
- No FPS claim is made before real headset testing.

## Integration
- Assets/Scripts/EscapeRoom/EscapeRoomBody.cs
- Assets/Scripts/EscapeRoom/EscapeRoomRuntime.cs
- Hooks in SketchControlsScript.cs, GUI/AdminPanel.cs, and Save/SaveLoadScript.cs.
- Upstream Unity version: 6000.6.0f1.

## Build
The upstream GitHub Actions Builds workflow has an Android Meta Quest target (OpenXR/IL2CPP). Fork workflows may need to be enabled first. The inherited workflow builds multiple platforms; a Quest-only workflow has not been installed. Unity licensing and the successful CI build must still be verified. Do not install an APK over the official Open Brush app without checking the package ID/signature.

## First headset smoke test
1. Open a blank mixed-reality sketch; draw a floor and a separate ball.
2. Select the ball, enable grabbable and physics, leave hitbox/gravity enabled.
3. Start test while standing in the same position; check the ball lands on the static floor.
4. Grab and drop the ball. Stop test and verify the original brush geometry is restored.
5. Configure a contact rule between two named drawings. Save, reopen the sketch, test the event again.
6. Test animated/particle brushes, selection edits, undo/redo, and frame rate on Quest 3S.

Based on Open Brush, licensed under Apache-2.0. Preserve upstream license and notices.

## CI validation
Request a first upstream CI build of the prototype. The inherited build matrix includes the Quest Android APK as well as other platforms.

Retry after enabling the fork workflow.
