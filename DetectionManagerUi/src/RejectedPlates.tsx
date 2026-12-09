import { useMemo, useState } from "react";
import { Link, useNavigate, useParams } from "react-router-dom";
import { useQueryClient } from "@tanstack/react-query";
import { Trash2 } from "lucide-react";
import { DataTable } from "primereact/datatable";
import { Column } from "primereact/column";
import { ActionBar } from "./ActionBar";
import { useConfirmDelete } from "./DeleteConfirmation";
import { ApiError, type RejectedPlateDeletionRequest } from "./api";
import { rejectedPlateDateRange } from "./historyDeletion";
import { HistoryDeletionProgress } from "./HistoryDeletionProgress";
import { RejectedPlateImage } from "./RejectedPlateImage";
import { detectionPanelQuery } from "./detectionFeed";
import { detectionPercent, rejectedPlateReason } from "./detectionPresentation";
import { useDeleteRejectedPlate, useDeleteRejectedPlateArchive, useEvents, useRejectedPlate } from "./hooks";
import { translateText, useLanguage } from "./i18n";
import type { DetectionEvent } from "./types";

const pageSize = 50;
const path = "/rejected-plates";
const cameraName = (item: DetectionEvent) => String(item.source.cameraName || item.source.cameraId || "—");

function RawText({ item }: { item: DetectionEvent }) {
  const raw = item.components.plate?.plateText;
  return typeof raw === "string" && raw.length > 0
    ? <bdi className="rejected-ocr" translate="no" dir="ltr">{raw}</bdi> : <span>خوانده نشد</span>;
}

export function RejectedPlates() {
  const { eventId } = useParams();
  const { language } = useLanguage();
  const navigate = useNavigate();
  const client = useQueryClient();
  const confirmDelete = useConfirmDelete();
  const [beforePages, setBeforePages] = useState<number[]>([]);
  const before = beforePages[beforePages.length - 1];
  const list = useEvents(detectionPanelQuery("rejected"), pageSize + 1, before);
  const detail = useRejectedPlate(eventId);
  const deletion = useDeleteRejectedPlate();
  const archiveDeletion = useDeleteRejectedPlateArchive();
  const [scope, setScope] = useState<"all" | "range">("all");
  const [fromDay, setFromDay] = useState("");
  const [toDay, setToDay] = useState("");
  const selection: RejectedPlateDeletionRequest | undefined = scope === "all" ? { scope } : rejectedPlateDateRange(fromDay, toDay);
  const fa = language === "fa";
  const busy = deletion.isPending || archiveDeletion.isPending;
  const date = useMemo(() => new Intl.DateTimeFormat(language === "fa" ? "fa-IR" : "en-GB", { dateStyle: "short", timeStyle: "medium" }), [language]);
  const formatDate = (value: unknown) => {
    const time = typeof value === "string" ? Date.parse(value) : NaN;
    return Number.isFinite(time) ? date.format(time) : "—";
  };
  const rows = list.data?.slice(0, pageSize) ?? [];
  const missing = detail.error instanceof ApiError && detail.error.status === 404;
  const item = !missing ? detail.data : undefined;
  const plate = item?.components.plate;

  const remove = async () => {
    if (!item || busy) return;
    const question = language === "fa" ? `رکورد تشخیص نادرست شمارهٔ ${item.sequence} و تصاویر آن حذف شوند؟`
      : `Delete rejected plate record #${item.sequence} and its images?`;
    if (await confirmDelete(question)) deletion.mutate(item.eventId, { onSuccess: () => navigate(path, { replace: true }) });
  };
  const removeArchive = async () => {
    if (!selection || busy) return;
    const dates = new Intl.DateTimeFormat(fa ? "fa-IR" : "en-GB", { dateStyle: "medium" });
    const question = selection.scope === "all"
      ? (fa ? "همهٔ رکوردهای تشخیص نادرست و تصاویر آن‌ها حذف شوند؟" : "Delete every rejected plate record and its images?")
      : (fa ? `رکوردهای تشخیص نادرست از ${dates.format(new Date(selection.fromUtc))} تا ${dates.format(new Date(selection.toUtc))} و تصاویر آن‌ها حذف شوند؟`
        : `Delete rejected plate records from ${dates.format(new Date(selection.fromUtc))} through ${dates.format(new Date(selection.toUtc))}, including their images?`);
    if (await confirmDelete(question)) archiveDeletion.mutate(selection, { onSuccess: status => {
      if (status.deletedCount > 0 || status.state === "Completed") {
        setBeforePages([]);
        if (eventId) navigate(path, { replace: true });
      }
    } });
  };
  const selectPage = (next: number[]) => {
    setBeforePages(next);
    if (eventId) navigate(path);
  };
  return <section className="history-page rejected-history">
    <header className="history-page-head rejected-archive-head"><h1>تشخیص نادرست</h1>
      <div className="event-delete-tools">
        <label>{fa ? "بازهٔ حذف" : "Deletion range"} <select className="toolbar-select" disabled={busy} value={scope}
          onChange={event => setScope(event.target.value === "range" ? "range" : "all")}>
          <option value="all">{fa ? "همهٔ آرشیو" : "Entire archive"}</option>
          <option value="range">{fa ? "بازهٔ سفارشی" : "Custom range"}</option>
        </select></label>
        {scope === "range" && <>
          <label>{fa ? "از تاریخ" : "From"} <input className="toolbar-select event-date-input" type="date" disabled={busy}
            value={fromDay} max={toDay || undefined} onChange={event => setFromDay(event.target.value)} /></label>
          <label>{fa ? "تا تاریخ" : "Through"} <input className="toolbar-select event-date-input" type="date" disabled={busy}
            value={toDay} min={fromDay || undefined} onChange={event => setToDay(event.target.value)} /></label>
        </>}
      </div>
    </header>
    <ActionBar>
      {item && <button type="button" className="button danger" onClick={remove} disabled={busy}><Trash2 size={16} />حذف این رکورد</button>}
      <button type="button" className="button danger" onClick={removeArchive} disabled={busy || !selection || list.isPending || list.isError || (!before && !rows.length)}>
        <Trash2 size={16} />{scope === "all" ? (fa ? "حذف کل آرشیو" : "Delete entire archive") : (fa ? "حذف بازهٔ انتخابی" : "Delete selected range")}
      </button>
    </ActionBar>
    {archiveDeletion.progress && <HistoryDeletionProgress status={archiveDeletion.progress} connectionLost={archiveDeletion.connectionLost}
      onCancel={archiveDeletion.cancel} onClose={archiveDeletion.closeProgress} />}
    {archiveDeletion.isError && <p role="alert">{archiveDeletion.error.message}</p>}
    {eventId && <section className="panel event-preview">
      <header className="history-preview-heading"><span>جزئیات رخداد {item && <b translate="no">#{item.sequence}</b>}</span><Link className="button ghost" to={path}>بستن</Link></header>
      {detail.isPending && <p role="status">در حال دریافت رخدادها…</p>}
      {detail.isError && <p role="alert">{missing ? "رکورد پیدا نشد" : "دریافت رخدادها ناموفق بود"}</p>}
      {item && plate && <>
        <div className="event-record-meta">
          <span><b>متن خام OCR</b><RawText item={item} /></span>
          <span><b>علت رد</b>{rejectedPlateReason(plate.rejectionReason)}</span>
          <span><b>اطمینان OCR</b><bdi>{detectionPercent(plate.recognitionConfidence)}</bdi></span>
          <span><b>اطمینان تشخیص</b><bdi>{detectionPercent(plate.confidence)}</bdi></span>
          <span><b>دوربین</b><span translate="no">{cameraName(item)}</span></span>
          <span><b>زمان</b><time translate="no" dateTime={item.occurredAtUtc}>{formatDate(item.occurredAtUtc)}</time></span>
          <span><b>تعداد مشاهده</b>{Number(item.source.sightingCount ?? 1).toLocaleString(language === "fa" ? "fa-IR" : "en-GB")}</span>
          <span><b>آخرین مشاهده</b><time translate="no">{formatDate(item.source.lastSeenAtUtc ?? item.occurredAtUtc)}</time></span>
        </div>
        {item.artifacts.length > 0 && <div className="artifact-grid">{item.artifacts.map(image => {
          const label = image.type === "PlateCrop" ? "برش پلاک" : image.type === "FullFrameRaw" ? "تصویر کامل" : image.type;
          return <RejectedPlateImage key={image.artifactId} eventId={item.eventId} image={image} label={translateText(label, language)} openable />;
        })}</div>}
        {deletion.isError && <p role="alert">{deletion.error.message}</p>}
      </>}
    </section>}
    <section className="panel events-panel" aria-label={translateText("تشخیص نادرست", language)}>
      {list.isPending && <p role="status">در حال دریافت رخدادها…</p>}
      {list.isError && <p role="alert">دریافت رخدادها ناموفق بود</p>}
      {list.isSuccess && !rows.length && <p role="status">رکوردی ثبت نشده است</p>}
      {rows.length > 0 && <DataTable<DetectionEvent[]> className="app-grid" value={rows} dataKey="eventId" size="small" showGridlines rowHover
        tableStyle={{ minWidth: '850px' }} aria-label={translateText("تشخیص نادرست", language)}
        selectionMode="single" selection={rows.find(row => row.eventId === eventId) ?? null} metaKeySelection={false}
        onSelectionChange={event => {
          if (!event.value) return;
          deletion.reset();
          client.setQueryData(["rejected-plate", event.value.eventId], event.value);
          navigate(`${path}/${encodeURIComponent(event.value.eventId)}`);
        }}>
        <Column header={translateText("متن خام OCR", language)} body={(row: DetectionEvent) =>
          <Link className="grid-link" to={`${path}/${encodeURIComponent(row.eventId)}`} aria-current={row.eventId === eventId ? "true" : undefined}
            onClick={() => { deletion.reset(); client.setQueryData(["rejected-plate", row.eventId], row); }}>
            <RawText item={row} /><span className="grid-muted" translate="no">#{row.sequence}</span></Link>} />
        <Column header={translateText("علت رد", language)} body={(row: DetectionEvent) => translateText(rejectedPlateReason(row.components.plate?.rejectionReason), language)} />
        <Column header={translateText("اطمینان OCR", language)} body={(row: DetectionEvent) => <bdi dir="ltr">{detectionPercent(row.components.plate?.recognitionConfidence)}</bdi>} />
        <Column header={translateText("دوربین", language)} body={(row: DetectionEvent) => <span translate="no">{cameraName(row)}</span>} />
        <Column header={translateText("زمان", language)} body={(row: DetectionEvent) => <time translate="no" dateTime={row.occurredAtUtc}>{formatDate(row.occurredAtUtc)}</time>} />
        <Column header={translateText("تعداد مشاهده", language)} body={(row: DetectionEvent) => Number(row.source.sightingCount ?? 1).toLocaleString(fa ? "fa-IR" : "en-GB")} />
      </DataTable>}
      {(beforePages.length > 0 || (list.data?.length ?? 0) > pageSize) && <div className="event-pagination">
        <button className="button" disabled={!beforePages.length} onClick={() => selectPage(beforePages.slice(0, -1))}>قبلی</button>
        <span translate="no">{(beforePages.length + 1).toLocaleString(language === "fa" ? "fa-IR" : "en-GB")}</span>
        <button className="button" disabled={(list.data?.length ?? 0) <= pageSize} onClick={() => selectPage([...beforePages, rows[rows.length - 1].sequence])}>بعدی</button>
      </div>}
    </section>
  </section>;
}
