import { useEffect, useId, useRef } from "react";
import { useLanguage } from "./i18n";

export function HistoryDeleteDialog({ message, onConfirm, onCancel }: {
  message: string;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  const { language } = useLanguage();
  const dialog = useRef<HTMLDialogElement>(null);
  const settled = useRef(false);
  const titleId = useId();
  const messageId = useId();
  useEffect(() => {
    const element = dialog.current!;
    const previousFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    // The HTML dialog keeps focus inside the confirmation without blocking
    // JavaScript, polling or the embedded browser as window.confirm does.
    element.showModal();
    return () => {
      element.close();
      if (previousFocus?.isConnected) previousFocus.focus({ preventScroll: true });
    };
  }, []);
  const finish = (action: () => void) => {
    if (settled.current) return;
    settled.current = true;
    action();
  };
  return <dialog ref={dialog} className="history-delete-dialog" aria-labelledby={titleId} aria-describedby={messageId}
    dir={language === "fa" ? "rtl" : "ltr"} onCancel={(event) => { event.preventDefault(); finish(onCancel); }}>
    <h2 id={titleId}>{language === "fa" ? "تأیید حذف" : "Confirm deletion"}</h2>
    <p id={messageId}>{message}</p>
    <div className="history-delete-dialog-actions">
      <button type="button" className="button ghost" onClick={() => finish(onCancel)}>{language === "fa" ? "انصراف" : "Cancel"}</button>
      <button type="button" className="button danger" onClick={() => finish(onConfirm)}>{language === "fa" ? "حذف" : "Delete"}</button>
    </div>
  </dialog>;
}
