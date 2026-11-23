import { createContext, useContext, useId, useMemo, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { useLanguage } from './i18n'

const ActionContext = createContext<{ host: HTMLElement | null; setHost: (host: HTMLElement | null) => void } | null>(null)
const VisibilityContext = createContext(true)

/** Each page or modal owns one footer, outside its scrolling content. */
export function ActionBarProvider({ children }: { children: ReactNode }) {
  const [host, setHost] = useState<HTMLElement | null>(null)
  const value = useMemo(() => ({ host, setHost }), [host])
  return <ActionContext.Provider value={value}>{children}</ActionContext.Provider>
}

export function ActionBarOutlet() {
  const context = useContext(ActionContext)
  const { language } = useLanguage()
  return <footer ref={context?.setHost} className="app-action-bar" dir={language === 'fa' ? 'rtl' : 'ltr'}
    aria-label={language === 'fa' ? 'عملیات صفحه' : 'Page actions'} />
}

/** Hidden editors stay mounted to preserve drafts, but do not publish actions. */
export function ActionVisibility({ active, children }: { active: boolean; children: ReactNode }) {
  const parent = useContext(VisibilityContext)
  return <VisibilityContext.Provider value={parent && active}>{children}</VisibilityContext.Provider>
}

export function ActionBar({ children, active = true }: { children: ReactNode; active?: boolean }) {
  const context = useContext(ActionContext)
  const visible = useContext(VisibilityContext)
  if (!active || !visible || !context?.host) return null
  return createPortal(<div className="action-bar-group">{children}</div>, context.host)
}

const RecordContext = createContext<{ selected?: string; select: (id: string) => void; name: string } | null>(null)

export function RecordActionScope({ children }: { children: ReactNode }) {
  const [selected, select] = useState<string>()
  const name = useId()
  return <RecordContext.Provider value={{ selected, select, name }}>{children}</RecordContext.Provider>
}

/** Row selection stays beside its data; its commands join the page footer. */
export function RecordActions({ id, label, children }: { id: string; label: string; children: ReactNode }) {
  const context = useContext(RecordContext)
  const { language } = useLanguage()
  if (!context) return null
  return <>
    <label className="record-selector"><input type="radio" name={context.name} checked={context.selected === id}
      onChange={() => context.select(id)} aria-label={`${language === 'fa' ? 'انتخاب' : 'Select'} ${label}`} />
      {language === 'fa' ? 'انتخاب' : 'Select'}
    </label>
    <ActionBar active={context.selected === id}><span className="action-context" translate="no">{label}</span>{children}</ActionBar>
  </>
}
