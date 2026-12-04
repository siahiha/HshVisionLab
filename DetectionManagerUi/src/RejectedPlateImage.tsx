import { useEffect, useRef, useState } from "react";
import { ImageOff } from "lucide-react";
import { api, rejectedArtifactPath, serviceUrl } from "./api";
import type { Artifact } from "./types";

export function RejectedPlateImage({ eventId, image, label, openable = false }: {
  eventId: string; image: Artifact; label: string; openable?: boolean;
}) {
  const container = useRef<HTMLElement | null>(null);
  const path = rejectedArtifactPath(eventId, image.artifactId, image.downloadUrl);
  const [loaded, setLoaded] = useState<{ path: string; url: string }>();
  const src = loaded?.path === path ? loaded?.url : undefined;
  useEffect(() => {
    if (!path || !container.current) return;
    const request = new AbortController();
    let url: string | undefined;
    const load = async () => {
      try {
        url = await api.loadImage(serviceUrl(path), { signal: request.signal, redirect: "error" });
        if (request.signal.aborted) URL.revokeObjectURL(url);
        else setLoaded({ path, url });
      } catch { /* Missing or expired images keep the placeholder. */ }
    };
    const observer = new IntersectionObserver(entries => {
      if (entries.some(entry => entry.isIntersecting)) {
        observer.disconnect();
        void load();
      }
    }, { rootMargin: "100px" });
    observer.observe(container.current);
    return () => {
      observer.disconnect();
      request.abort();
      if (url) URL.revokeObjectURL(url);
    };
  }, [path]);
  const ref = (node: HTMLElement | null) => { container.current = node };
  const content = src ? <img alt={label} src={src} decoding="async" /> : <ImageOff size={20} aria-label={label} />;
  return openable ? <a className="artifact" ref={ref} href={src} target="_blank" rel="noreferrer">{content}<span>{label}</span></a>
    : <span className="rejected-thumbnail" ref={ref}>{content}</span>;
}
