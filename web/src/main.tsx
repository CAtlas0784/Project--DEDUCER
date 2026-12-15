import { createRoot } from 'react-dom/client'
import { App } from './App'
import { LanguageProvider } from './lib/lang'
import { Toasts } from './ui'
import './index.css'
import { prepareRenderer } from './viewer/viewport'

;(window as unknown as { deducerPrepareRenderer: typeof prepareRenderer }).deducerPrepareRenderer = prepareRenderer
const boot = () => createRoot(document.getElementById('root')!).render(<LanguageProvider><App /><Toasts /></LanguageProvider>)
// WebGPU prototype (docs/WEBGPU_PORT_PLAN.md): only when asked for; the default path starts the app exactly as before.
if (localStorage.getItem('deducerRenderer') === 'webgpu') void prepareRenderer().finally(boot)
else boot()
