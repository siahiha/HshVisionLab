import { useEffect, useRef, useState } from 'react'
import { ImageOff } from 'lucide-react'
import { api, serviceUrl } from './api'

export function AuthenticatedImage({ path, label, openable = false }: {
  path?: string; label: string; openable?: boolean;
}) {
  const container = useRef<HTMLElement | null>(null)
  const [loaded, setLoaded] = useState<{ path: string; url: string }>()
  const src = loaded?.path === path ? loaded?.url : undefined
  useEffect(() => {
    if (!path || !container.current) return
    const controller = new AbortController()
    let url: string | undefined
    const load = async () => {
      try {
        url = await api.loadImage(serviceUrl(path), { signal: controller.signal, redirect: 'error' })
        if (controller.signal.aborted) URL.revokeObjectURL(url)
        else setLoaded({ path, url })
      } catch { /* Missing images retain their placeholder. */ }
    }
    const observer = new IntersectionObserver(entries => {
      if (entries.some(entry => entry.isIntersecting)) {
        observer.disconnect()
        void load()
      }
    }, { rootMargin: '100px' })
    observer.observe(container.current)
    return () => {
      observer.disconnect()
      controller.abort()
      if (url) URL.revokeObjectURL(url)
    }
  }, [path])
  const ref = (node: HTMLElement | null) => { container.current = node }
  const content = src ? <img alt={label} src={src} decoding="async" /> : <ImageOff size={20} aria-label={label} />
  return openable ? <a className="artifact" ref={ref} href={src} target="_blank" rel="noreferrer">{content}<span>{label}</span></a>
    : <span className="rejected-thumbnail" ref={ref}>{content}</span>
}
