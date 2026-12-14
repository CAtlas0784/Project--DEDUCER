// WebGPU probe for the WebView2 window (0.8.3). Run:
//   Deducer.exe --selftest <outdir> --script scripts/selftest/webgpu_probe.js
// Result: one log line starting "WEBGPU_PROBE " followed by JSON (read it from <outdir>/selftest.log), and a verdict line.
// It only asks the browser for an adapter and a device; nothing in the viewer is changed.
const out = { origin: location.origin, secureContext: window.isSecureContext, userAgent: navigator.userAgent, hasNavigatorGpu: typeof navigator.gpu !== 'undefined' }
try {
  if (navigator.gpu) {
    out.preferredCanvasFormat = navigator.gpu.getPreferredCanvasFormat?.()
    out.wgslLanguageFeatures = navigator.gpu.wgslLanguageFeatures ? [...navigator.gpu.wgslLanguageFeatures] : null
    for (const [label, opts] of [['default', {}], ['highPerformance', { powerPreference: 'high-performance' }], ['fallback', { forceFallbackAdapter: true }]]) {
      const a = { label }
      try {
        const adapter = await navigator.gpu.requestAdapter(opts)
        if (!adapter) { a.adapter = null; out[label] = a; continue }
        const info = adapter.info ?? (adapter.requestAdapterInfo ? await adapter.requestAdapterInfo() : null)
        a.info = info ? { vendor: info.vendor, architecture: info.architecture, device: info.device, description: info.description, subgroupMinSize: info.subgroupMinSize, subgroupMaxSize: info.subgroupMaxSize } : null
        a.isFallbackAdapter = adapter.isFallbackAdapter
        a.features = [...adapter.features].sort()
        a.limits = {}; for (const k in adapter.limits) a.limits[k] = adapter.limits[k]
        try {
          const device = await adapter.requestDevice()
          a.device = 'ok'
          // A real compute dispatch, so "adapter exists" is not mistaken for "can run shaders".
          const module = device.createShaderModule({ code: '@group(0) @binding(0) var<storage, read_write> d: array<u32>; @compute @workgroup_size(64) fn main(@builtin(global_invocation_id) i: vec3<u32>) { d[i.x] = i.x * 2u + 1u; }' })
          const buf = device.createBuffer({ size: 256, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC })
          const read = device.createBuffer({ size: 256, usage: GPUBufferUsage.MAP_READ | GPUBufferUsage.COPY_DST })
          const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module, entryPoint: 'main' } })
          const group = device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: [{ binding: 0, resource: { buffer: buf } }] })
          const enc = device.createCommandEncoder(); const pass = enc.beginComputePass()
          pass.setPipeline(pipeline); pass.setBindGroup(0, group); pass.dispatchWorkgroups(1); pass.end()
          enc.copyBufferToBuffer(buf, 0, read, 0, 256); device.queue.submit([enc.finish()])
          await read.mapAsync(GPUMapMode.READ)
          const v = new Uint32Array(read.getMappedRange().slice(0)); read.unmap()
          a.computeCheck = v[0] === 1 && v[1] === 3 && v[63] === 127 ? 'ok' : 'wrong ' + [...v.slice(0, 4)]
          device.destroy()
        } catch (e) { a.device = 'failed: ' + e }
      } catch (e) { a.error = String(e) }
      out[label] = a
    }
  }
} catch (e) { out.error = String(e && e.stack || e) }
log('WEBGPU_PROBE ' + JSON.stringify(out))
const usable = out.default?.device === 'ok' && out.default?.computeCheck === 'ok'
log('WEBGPU_VERDICT ' + (usable ? 'usable adapter, device and compute dispatch work' : out.hasNavigatorGpu ? 'navigator.gpu exists but no usable device (see WEBGPU_PROBE)' : 'navigator.gpu missing'))
