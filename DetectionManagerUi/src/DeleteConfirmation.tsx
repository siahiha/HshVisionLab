import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { HistoryDeleteDialog } from './HistoryDeleteDialog'
import { translateText, useLanguage } from './i18n'

const ConfirmContext = createContext<(message: string) => Promise<boolean>>(() => Promise.resolve(false))

export function DeleteConfirmationProvider({ children }: { children: ReactNode }) {
  const { language } = useLanguage()
  const [message, setMessage] = useState<string>()
  const pending = useRef<((confirmed: boolean) => void) | undefined>()
  const confirm = useCallback((text: string) => {
    // A repeated click cannot replace the item already awaiting confirmation.
    if (pending.current) return Promise.resolve(false)
    return new Promise<boolean>(resolve => { pending.current = resolve; setMessage(text) })
  }, [])
  const settle = (confirmed: boolean) => {
    const resolve = pending.current
    pending.current = undefined
    setMessage(undefined)
    resolve?.(confirmed)
  }
  useEffect(() => () => { pending.current?.(false) }, [])
  return <ConfirmContext.Provider value={confirm}>
    {children}
    {message !== undefined && <HistoryDeleteDialog message={translateText(message, language)}
      onConfirm={() => settle(true)} onCancel={() => settle(false)} />}
  </ConfirmContext.Provider>
}

export const useConfirmDelete = () => useContext(ConfirmContext)
