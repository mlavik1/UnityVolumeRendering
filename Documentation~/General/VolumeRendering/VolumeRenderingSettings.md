# Volume rendering appearance settings

**Table of contents:**
<!-- TOC -->

- [Render Mode](#render-mode)
- [Visible value range](#visible-value-range)
- [Lighting](#lighting)
- [Shadow volumes](#shadow-volumes)
- [Cubic interpolation](#cubic-interpolation)
- [Early ray termination](#early-ray-termination)

<!-- /TOC -->

To modify the appearance settings of a volume rendered dataset, simply select the object in the scene / scene hierarchy - and you will find the appearance settings under "Volume Rendered Object" in the inspector.

<img src="inspector.png" width="400px">

## Render mode

<img src="rendermode.png" width="300px">

There are 3 render modes:
- Direct Volume Rendering (raymarching, using transfer functions)
- Maximum Intensity Projection (shows the maximum density)
- Isosurface Rendering (raymarching, stops when it hits a surface)

## Visible value range

Voxels with values outside of the visible value range are not rendered. The slider in the inspector uses normalised values, where 0.0 is the lowest and 1.0 is the highest value in the dataset.

From code, you can set the range using either normalised values or original data values (usually Hounsfield units, for CT scans):

```csharp
// Normalised values
volumeRenderedObject.SetVisibilityWindow(0.4f, 1.0f);
// Original data values
volumeRenderedObject.SetVisibilityWindowFromDataValues(300.0f, 2000.0f);
```

Changing the render mode resets the visible value range.

## Lighting

You can enable lighting to get more realistic visualisation.

<img src="lighting.png" width="300px">

This comes at a cost, and performance may suffer (both memory and rendering speed).

To apply lighting to the volume rendering, we calculate the gradient at each voxel and use this to calculate a normal, which we use to apply phong lighting.

## Shadow volumes

Improve the rendered image by using shadow volumes.
This is expensive, but there are ways to still get good performance with this enabled. See [shadow volume documentation](ShadowVolumes.md)

## Cubic interpolation

<img src="cubic-interpolation.png" width="300px">

To reduce so-called "staircase artifacts", you can enable cubic interpolation.

<img src="cubic-sampling-results.png" width="400px">

This can be quite expensive in terms of performance - especially when lighting is enabled!

# Early ray termination

To improve performance, the raymarching shader may optionally exit early when enough samples have been accumulated.
This is a very simple optimisation that improves performance by avoiding enumeration of invisible voxels.

You usually want to leave this setting enabled, since it improves performance considerably - usually without any noticable visual changes.
