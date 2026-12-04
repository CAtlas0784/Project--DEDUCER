import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import { get, send, type Settings } from './api'
import { toast } from '@/ui'

export type Language = 'th' | 'en'
type Value = { language: Language; setLanguage: (value: Language) => void; t: (th: string, en: string) => string }
const Context = createContext<Value>({ language: 'th', setLanguage: () => {}, t: (th) => th })

export function LanguageProvider({ children }: { children: ReactNode }) {
  const [language, set] = useState<Language>('th')
  useEffect(() => {
    get<Settings>('settings').then((s) => { if (s.language === 'en' || s.language === 'th') set(s.language) }).catch(() => {})
  }, [])
  useEffect(() => { document.documentElement.lang = language }, [language])
  const setLanguage = (value: Language) => {
    set(value)
    send('PUT', 'settings', { language: value }).catch(() =>
      toast(value === 'en' ? 'Could not save the language' : 'บันทึกภาษาไม่สำเร็จ', true))
  }
  return <Context.Provider value={{ language, setLanguage, t: (th, en) => (language === 'en' ? en : th) }}>{children}</Context.Provider>
}

export const useLang = () => useContext(Context)
