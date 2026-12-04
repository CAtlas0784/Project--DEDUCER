import { createRoot } from 'react-dom/client'
import { App } from './App'
import { LanguageProvider } from './lib/lang'
import { Toasts } from './ui'
import './index.css'

createRoot(document.getElementById('root')!).render(<LanguageProvider><App /><Toasts /></LanguageProvider>)
