import React, { useEffect, useMemo, useRef, useState } from "react";
import { DataTable } from "primereact/datatable";
import { Column } from "primereact/column";
import {
  BrowserRouter,
  Link,
  NavLink,
  Route,
  Routes,
  useSearchParams,
  useLocation,
  useNavigate,
  useParams,
} from "react-router-dom";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { translateText, useLanguage } from "./i18n";
import { useTheme } from "./theme";
import {
  Activity,
  AlertTriangle,
  Archive,
  BellRing,
  Camera,
  CheckCircle2,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  CircleGauge,
  Copy,
  Database,
  Download,
  Eye,
  FileJson,
  FolderOpen,
  Gauge,
  Hand,
  ImageOff,
  LayoutDashboard,
  Menu,
  Maximize2,
  Minimize2,
  Moon,
  Move,
  Pause,
  Pencil,
  ParkingCircle,
  Play,
  Plus,
  Radio,
  RefreshCw,
  Save,
  ScanLine,
  Search,
  Server,
  Settings,
  ShieldCheck,
  SlidersHorizontal,
  Sun,
  Trash2,
  UserRound,
  UsersRound,
  Video,
  Wifi,
  X,
  Zap,
} from "lucide-react";
import { api, ApiError, eventHistoryQuery, serviceUrl } from "./api";
import type { EventDeletionRequest } from "./api";
import { HistoryDeleteDialog } from "./HistoryDeleteDialog";
import { HistoryDeletionProgress } from "./HistoryDeletionProgress";
import { ActionBar, ActionBarOutlet, ActionBarProvider, ActionVisibility, RecordActionScope, RecordActions } from "./ActionBar";
import { DeleteConfirmationProvider, useConfirmDelete } from "./DeleteConfirmation";
import { DatabaseMaintenancePanel } from "./DatabaseMaintenancePanel";
import { deletionFailureMessage } from "./historyDeletion";
import { detectionPreviews, detectionSummaries } from "./detectionPresentation";
import { DetectionHistoryCards } from "./DetectionHistoryCards";
import { RejectedPlates } from "./RejectedPlates";
import { ParkingPage, ParkingSessionProvider } from "./ParkingPage";
import { CameraSourceFields } from "./CameraSourceFields";
import { CameraPropertyFields, validReconnectDelay } from "./CameraPropertyFields";
import { detectionPanelLimit, detectionPanelQuery } from "./detectionFeed";
import type { DetectionPanelMode } from "./detectionFeed";
import {
  keys,
  useCamera,
  useCameraAction,
  useCameraMutation,
  useCameras,
  useCapabilities,
  useDeleteEvents,
  useDetectionStream,
  useEvent,
  useEvents,
  useInvocationLogs,
  useInvocationMutation,
  useInvocations,
  useModels,
  usePeople,
  usePalmPeople,
  usePalmPeopleSummary,
  usePersonPalmSamples,
  usePersonPlates,
  usePersonSamples,
  useServiceStatus,
  useSettings,
  useTriggerMutation,
  useTriggers,
} from "./hooks";
import type {
  CameraSettings,
  CameraStatus,
  ClientSubscription,
  ClientSubscriptionProfile,
  DetectionEvent,
  FaceIdentity,
  FaceSample,
  FaceSimilarityPair,
  PalmSample,
  PalmIdentity,
  PalmSimilarityPair,
  PersonPlate,
  LiveOverlayDetection,
  LiveOverlaySnapshot,
  ModelInfo,
  NamedRoi,
  ProcessingTask,
  RoiPoint,
  ServiceSettings,
  TriggerDefinition,
  TriggerTestEvaluationResult,
  InvocationDefinition,
  InvocationMapping,
  InvocationLog,
} from "./types";

const navItems = [
  { to: "/", label: "نمای کلی", icon: LayoutDashboard, end: true },
  { to: "/cameras", label: "مدیریت دوربین‌ها", icon: Camera },
  { to: "/parking", label: "کنترل جای پارک‌ها", icon: ParkingCircle },
  { to: "/faces", label: "مدیریت افراد", icon: UsersRound },
  { to: "/events", label: "تاریخچه تشخیص", icon: Archive },
  { to: "/rejected-plates", label: "تشخیص نادرست", icon: ScanLine },
  { to: "/triggers", label: "تریگرها و کلاینت‌ها", icon: BellRing },
  { to: "/invocations", label: "فراخوانی‌ها", icon: Zap },
  { to: "/settings", label: "تنظیمات سرویس", icon: Settings },
];
const n = (v: unknown, fallback = 0) =>
  typeof v === "number" && Number.isFinite(v) ? v : fallback;
const s = (v: unknown, fallback = "") => (typeof v === "string" ? v : fallback);
const newId = () =>
  typeof crypto !== "undefined" && typeof crypto.randomUUID === "function"
    ? crypto.randomUUID().replaceAll("-", "")
    : `${Date.now().toString(36)}${Math.random().toString(36).slice(2)}${Math.random().toString(36).slice(2)}`;
const clone = <T,>(value: T): T => structuredClone(value);
const storedOptionKey = (task: ProcessingTask, key: string) => {
  const pascal = key[0].toUpperCase() + key.slice(1);
  return task.options && !(key in task.options) && pascal in task.options ? pascal : key;
};
const option = (task: ProcessingTask, key: string, fallback: unknown) =>
  task.options?.[storedOptionKey(task, key)] ?? fallback;
const setOption = (
  task: ProcessingTask,
  key: string,
  value: unknown,
): ProcessingTask => ({ ...task, options: { ...task.options, [storedOptionKey(task, key)]: value } });
const processingType = (value: unknown) =>
  s(value).toLocaleLowerCase() === "face"
    ? "Face"
    : s(value).toLocaleLowerCase() === "plate"
      ? "Plate"
      : s(value);
const roiProcessingMode = (value: unknown): NamedRoi["processingMode"] =>
  s(value).toLocaleLowerCase() === "parallel" ? "Parallel" : "Sequential";
function normalizeCameraSettings(value: CameraSettings): CameraSettings {
  const raw = value as CameraSettings & { rois?: unknown[] };
  const rois = Array.isArray(raw.rois) ? raw.rois : [];
  return {
    ...raw,
    enabled: raw.enabled !== false,
    cameraCode: s(raw.cameraCode).trim(),
    reconnectDelaySec: raw.reconnectDelaySec ?? 3,
    processingSchemaVersion: 3,
    rois: rois.map((item, index) => {
      const roi = item as Partial<NamedRoi>;
      const points = Array.isArray(roi.points) ? roi.points : [];
      const tasks = Array.isArray(roi.processing) ? roi.processing : [];
      return {
        id: s(roi.id).trim() || newId(),
        name: s(roi.name).trim() || `ROI ${index + 1}`,
        enabled: roi.enabled !== false,
        processingMode: roiProcessingMode(roi.processingMode),
        points: points
          .filter(
            (point) =>
              point &&
              typeof (point as RoiPoint).x === "number" &&
              typeof (point as RoiPoint).y === "number",
          )
          .map((point) => ({
            x: Math.max(0, Math.min(1, (point as RoiPoint).x)),
            y: Math.max(0, Math.min(1, (point as RoiPoint).y)),
          })),
        processing: tasks.map((taskValue) => {
          const task = taskValue as Partial<ProcessingTask>;
          return {
            ...task,
            id: s(task.id).trim() || newId(),
            type: processingType(task.type),
            name:
              s(task.name).trim() || `${processingType(task.type)} detection`,
            enabled: task.enabled !== false,
            maxFps: n(task.maxFps, 8),
            threads: n(task.threads, 1),
            options:
              task.options && typeof task.options === "object"
                ? (task.options as Record<string, unknown>)
                : {},
          };
        }),
      };
    }),
  };
}
function prepareCameraForSave(value: CameraSettings): CameraSettings {
  const camera = normalizeCameraSettings(clone(value));
  camera.name = camera.name.trim();
  camera.sourceUrl = camera.sourceUrl.trim();
  camera.rois = camera.rois.map((roi) => ({
    ...roi,
    name: roi.name.trim(),
    processing: roi.processing.map((task) => ({
      ...task,
      type: processingType(task.type),
      name: task.name.trim(),
    })),
  }));
  const payload = camera as CameraSettings & { processing?: unknown };
  delete payload.processing;
  return camera;
}
function validateCameraDraft(camera: CameraSettings, savedReconnectDelay?: number): string[] {
  const errors: string[] = [];
  if (!camera.name.trim()) errors.push("نام دوربین الزامی است.");
  if (!camera.sourceUrl.trim()) errors.push("Source URL دوربین الزامی است.");
  if (camera.reconnectDelaySec !== savedReconnectDelay && !validReconnectDelay(camera.reconnectDelaySec))
    errors.push("فاصلهٔ اتصال مجدد باید بین ۱ تا ۱۲۰ ثانیه باشد.");
  const names = new Set<string>();
  for (const roi of camera.rois) {
    const roiName = roi.name.trim();
    if (!roiName) errors.push("نام ROI نمی‌تواند خالی باشد.");
    const nameKey = roiName.toLocaleLowerCase();
    if (names.has(nameKey)) errors.push(`نام ROI «${roiName}» تکراری است.`);
    names.add(nameKey);
    if (roi.enabled && roi.points.length < 3)
      errors.push(`ROI «${roiName || "بدون نام"}» حداقل به سه نقطه نیاز دارد.`);
    for (const task of roi.processing) {
      const type = processingType(task.type);
      if (type !== "Plate" && type !== "Face" && type !== "Palm")
        errors.push(
          `نوع task «${task.type}» در ROI «${roiName}» پشتیبانی نمی‌شود.`,
        );
    }
  }
  return [...new Set(errors)];
}
function fmtDate(value?: string) {
  if (!value) return "—";
  return new Intl.DateTimeFormat("fa-IR", {
    dateStyle: "short",
    timeStyle: "short",
  }).format(new Date(value));
}
function fmtUtcDate(value?: string) {
  if (!value) return "—";
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return "—";
  return new Intl.DateTimeFormat("fa-IR", {
    dateStyle: "short",
    timeStyle: "medium",
    timeZone: "UTC",
  }).format(date);
}
function fmtSendDuration(occurredAtUtc?: string, completedAtUtc?: string) {
  if (!completedAtUtc) return "در انتظار ارسال";
  const elapsedMs = new Date(completedAtUtc).getTime() - new Date(occurredAtUtc ?? "").getTime();
  if (!Number.isFinite(elapsedMs) || elapsedMs < 0) return "—";
  const totalSeconds = Math.floor(elapsedMs / 1000);
  const minutes = Math.floor(totalSeconds / 60);
  const seconds = totalSeconds % 60;
  return `${minutes.toLocaleString("fa-IR")} دقیقه و ${seconds.toLocaleString("fa-IR")} ثانیه`;
}
function effectiveInvocationCompletedAt(log: { status?: string; completedAtUtc?: string }) {
  return log.status?.toLocaleLowerCase() === "skipped" ? undefined : log.completedAtUtc;
}
function fmt(v: unknown, digits = 1) {
  return typeof v === "number" ? v.toFixed(digits) : "—";
}
function eventTitle(event: DetectionEvent) {
  const hasFace = Boolean(event.components.face);
  const hasPlate = Boolean(event.components.plate);
  const hasPalm = Boolean(event.components.palm);
  if (hasFace && hasPlate && hasPalm) return "چهره، کف دست و پلاک";
  if (hasFace && hasPlate) return "چهره و پلاک";
  if (hasPalm && hasPlate) return "کف دست و پلاک";
  if (hasPalm && hasFace) return "کف دست و چهره";
  return s(
    event.components.face?.label,
    s(event.components.palm?.label, s(event.components.plate?.plateText, event.eventType)),
  );
}
function objectValue(value: unknown): Record<string, unknown> {
  return typeof value === "object" && value !== null
    ? (value as Record<string, unknown>)
    : {};
}
function eventDetailRows(event: DetectionEvent) {
  return detectionSummaries(event).flatMap(detail => [
    { kind: detail.kind, label: detail.label, value: detail.value, confidence: detail.metrics[0].value },
    ...(detail.color ? [{ kind: detail.kind, label: "رنگ خودرو", value: detail.color.value, confidence: detail.color.score ?? "—" }] : []),
  ]);
}
function eventPreviewArtifacts(event: DetectionEvent) {
  return detectionPreviews(event).map(preview => preview.artifact);
}

function App() {
  const [mobile, setMobile] = useState(false);
  const { language, toggleLanguage } = useLanguage();
  const { theme, toggleTheme } = useTheme();
  const status = useServiceStatus();

  useEffect(() => {
    const root = document.getElementById("root");
    if (!root) return;

    let translating = false;
    let scheduled = false;

    const translateAttributes = (element: Element) => {
      if (element.closest("[translate='no']")) return;
      for (const name of ["title", "placeholder", "aria-label"]) {
        const value = element.getAttribute(name);
        if (!value) continue;
        const next = translateText(value, language);
        if (next !== value) element.setAttribute(name, next);
      }
    };

    const translateDom = () => {
      if (translating) return;
      translating = true;
      try {
        const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
        const nodes: Text[] = [];
        let current: Node | null;
        while ((current = walker.nextNode())) nodes.push(current as Text);

        for (const node of nodes) {
          const parent = node.parentElement;
          if (!parent || parent.closest("script,style,pre,code,[translate='no']")) continue;
          const value = node.nodeValue ?? "";
          const next = translateText(value, language);
          if (next !== value) node.nodeValue = next;
        }

        root
          .querySelectorAll("[title],[placeholder],[aria-label]")
          .forEach(translateAttributes);
      } finally {
        translating = false;
      }
    };

    const scheduleTranslation = () => {
      if (scheduled || translating) return;
      scheduled = true;
      requestAnimationFrame(() => {
        scheduled = false;
        translateDom();
      });
    };

    translateDom();
    const observer = new MutationObserver(scheduleTranslation);
    observer.observe(root, {
      subtree: true,
      childList: true,
      characterData: true,
      attributes: true,
      attributeFilter: ["title", "placeholder", "aria-label"],
    });

    return () => observer.disconnect();
  }, [language]);

  return (
    <BrowserRouter>
      <DeleteConfirmationProvider>
      <div className="app-shell">
        <div className="app-body">
        <aside className={`sidebar ${mobile ? "open" : ""}`}>
          <div className="brand">
            <div className="brand-mark">
              <Zap size={20} />
            </div>
            <div>
              <b>سرویس تشخیص</b>
              <span>شرکت علم و صنعت نوید</span>
            </div>
            <button
              className="icon-button mobile-close"
              onClick={() => setMobile(false)}
            >
              <X size={18} />
            </button>
          </div>
          <div className="workspace-label">محیط مدیریت سرویس</div>
          <nav>
            {navItems.map((item) => (
              <NavLink
                key={item.to}
                to={item.to}
                end={item.end}
                onClick={() => setMobile(false)}
                className={({ isActive }) =>
                  `nav-item ${isActive ? "active" : ""}`
                }
              >
                <item.icon size={17} />
                <span>{item.label}</span>
                {item.to === "/" && status.data?.ready && (
                  <i className="nav-pulse" />
                )}
              </NavLink>
            ))}
          </nav>
          <div className="sidebar-footer">
            <div className="connection-line">
              <i
                className={`status-dot ${status.data?.ready ? "online" : "warning"}`}
              />
              <span>
                {status.data?.ready
                  ? "سرویس آماده و متصل"
                  : "سرویس نیازمند بررسی"}
              </span>
            </div>
            <small>HshDetectionService · .NET 8</small>
          </div>
        </aside>
        {mobile && (
          <div className="sidebar-scrim" onClick={() => setMobile(false)} />
        )}
        <main className="main-area">
          <ActionBarProvider>
          <header className="topbar">
            <div className="breadcrumb">
              <button
                className="icon-button menu-button"
                onClick={() => setMobile(true)}
              >
                <Menu size={19} />
              </button>
              <Server size={16} />
              <span>{translateText("سرویس تشخیص", language)} /</span>
              <PageTitle />
            </div>
            <div className="topbar-actions">
              <button
                type="button"
                className="icon-button theme-button"
                onClick={toggleTheme}
                title={translateText(theme === "dark" ? "تم روز" : "تم شب", language)}
                aria-label={translateText(theme === "dark" ? "تم روز" : "تم شب", language)}
              >
                {theme === "dark" ? <Sun size={17} aria-hidden="true" /> : <Moon size={17} aria-hidden="true" />}
              </button>
              <button
                className="language-button"
                onClick={toggleLanguage}
                title={language === "fa" ? "English" : "فارسی"}
                aria-label={language === "fa" ? "English" : "فارسی"}
              >
                {language === "fa" ? "EN" : "فا"}
              </button>
              <span className="service-chip">
                <i
                  className={`status-dot ${status.data?.ready ? "online" : "warning"}`}
                />
                {status.data?.serviceNodeId
                  ? `Node ${status.data.serviceNodeId.slice(0, 8)}`
                  : "در حال اتصال"}
              </span>
              <div className="avatar">H</div>
            </div>
          </header>
          <div className="page-content">
            <ParkingSessionProvider>
            <Routes>
              <Route path="/" element={<Dashboard />} />
              <Route path="/cameras" element={<Cameras />} />
              <Route path="/parking" element={<ParkingPage />} />
              <Route path="/faces" element={<Faces />} />
              <Route path="/events" element={<Events />} />
              <Route path="/events/:eventId" element={<EventDetail />} />
              <Route path="/rejected-plates/:eventId?" element={<RejectedPlates />} />
              <Route path="/triggers" element={<Triggers />} />
              <Route path="/invocations" element={<Invocations />} />
              <Route path="/settings" element={<SettingsPage />} />
            </Routes>
            </ParkingSessionProvider>
          </div>
          <ActionBarOutlet />
          </ActionBarProvider>
        </main>
        </div>
      </div>
    </DeleteConfirmationProvider>
    </BrowserRouter>
  );
}
function PageTitle() {
  const location = useLocation();
  useDetectionStream();
  useEffect(() => {
    document.querySelector(".page-content")?.scrollTo({ top: 0, left: 0 });
  }, [location.pathname]);
  return (
    <b>
      {navItems.find(
        (item) =>
          item.to === location.pathname ||
          (item.to !== "/" && location.pathname.startsWith(item.to)),
      )?.label ?? "جزئیات"}
    </b>
  );
}
function PageHead({
  action,
  className,
}: {
  title: string;
  action?: React.ReactNode;
  className?: string;
}) {
  if (!action) return null;
  return (
    <div className={`page-head ${className ?? ""}`}>
      {action}
    </div>
  );
}
function Button({
  children,
  variant = "primary",
  icon: Icon,
  ...props
}: React.ButtonHTMLAttributes<HTMLButtonElement> & {
  variant?: "primary" | "soft" | "danger" | "ghost";
  icon?: typeof Save;
}) {
  return (
    <button type="button" className={`button ${variant}`} {...props}>
      {Icon && <Icon size={16} />}
      {children}
    </button>
  );
}
function Badge({
  children,
  tone = "neutral",
}: {
  children: React.ReactNode;
  tone?: "green" | "amber" | "red" | "blue" | "neutral";
}) {
  return (
    <span className={`badge ${tone}`}>
      <i />
      {children}
    </span>
  );
}
function Loading({ label = "در حال دریافت اطلاعات..." }: { label?: string }) {
  return (
    <div className="loading">
      <RefreshCw size={18} className="spin" />
      {label}
    </div>
  );
}
function ErrorBox({
  message = "ارتباط با سرویس برقرار نشد.",
}: {
  message?: string;
}) {
  return (
    <div className="error-box">
      <AlertTriangle size={19} />
      <div>
        <b>خطا در دریافت اطلاعات</b>
        <span>{message}</span>
      </div>
    </div>
  );
}
function Empty({
  icon: Icon = Database,
  title,
  text,
}: {
  icon?: typeof Database;
  title: string;
  text?: string;
}) {
  return (
    <div className="empty">
      <Icon size={30} />
      <b>{title}</b>
      {text && <span>{text}</span>}
    </div>
  );
}
function Field({
  label,
  children,
  wide = false,
  hint,
}: {
  label: string;
  children: React.ReactNode;
  wide?: boolean;
  hint?: string;
}) {
  return (
    <label className={`field ${wide ? "wide" : ""}`}>
      <span>
        {label}
        {hint && <small> · {hint}</small>}
      </span>
      {children}
    </label>
  );
}
function Toggle({
  checked,
  onChange,
  ariaLabel,
}: {
  checked: boolean;
  onChange: (value: boolean) => void;
  ariaLabel?: string;
}) {
  return (
    <label className="switch">
      <input
        type="checkbox"
        aria-label={ariaLabel}
        checked={checked}
        onChange={(e) => onChange(e.target.checked)}
      />
      <i />
    </label>
  );
}
function Stat({
  icon: Icon,
  label,
  value,
  detail,
  tone = "blue",
}: {
  icon: typeof Camera;
  label: string;
  value: string | number;
  detail?: string;
  tone?: string;
}) {
  return (
    <div className="stat-card">
      <div className={`stat-icon ${tone}`}>
        <Icon size={20} />
      </div>
      <div>
        <span>{label}</span>
        <strong>{value}</strong>
        {detail && <small>{detail}</small>}
      </div>
    </div>
  );
}

function Dashboard() {
  const status = useServiceStatus();
  const cameras = useCameras();
  const settings = useSettings();
  const [detectionMode, setDetectionMode] = useState<DetectionPanelMode>(() => {
    try { const saved = localStorage.getItem("hsh-dashboard-detection-mode"); return saved === "processing" || saved === "rejected" ? saved : "scenario"; }
    catch { return "scenario"; }
  });
  const events = useEvents(detectionPanelQuery(detectionMode), detectionPanelLimit);
  useEffect(() => {
    try { localStorage.setItem("hsh-dashboard-detection-mode", detectionMode); } catch { /* storage may be disabled */ }
  }, [detectionMode]);
  const people = usePeople();
  const navigate = useNavigate();
  const [focusedCameraId, setFocusedCameraId] = useState<string>();
  const [cameraPage, setCameraPage] = useState(0);
  const [commandBusy, setCommandBusy] = useState(false);
  const list = (cameras.data ?? []).filter((camera) => camera.enabled !== false);
  const cameraPageSize = 6;
  const cameraPageCount = Math.max(1, Math.ceil(list.length / cameraPageSize));
  const activeCameraPage = Math.min(cameraPage, cameraPageCount - 1);
  const visibleCameras = list.slice(
    activeCameraPage * cameraPageSize,
    (activeCameraPage + 1) * cameraPageSize,
  );
  const cameraPageStart = activeCameraPage * cameraPageSize;
  const cameraPageEnd = Math.min(cameraPageStart + cameraPageSize, list.length);
  useEffect(() => {
    setCameraPage((current) => Math.min(current, cameraPageCount - 1));
  }, [cameraPageCount]);
  const recent = events.data ?? [];
  const running = list.filter((item) => item.running).length;
  const runForAll = async (command: "start" | "stop") => {
    if (!list.length || commandBusy) return;
    setCommandBusy(true);
    try {
      await Promise.all(
        list
          .filter((camera) => (command === "start" ? !camera.running : camera.running))
          .map((camera) => api.cameraAction(camera.id, command)),
      );
      await cameras.refetch();
    } finally {
      setCommandBusy(false);
    }
  };
  return (
    <>
      <section className="hero-card">
        <div className="hero-copy">
          <Badge tone={status.data?.ready ? "green" : "amber"}>
            {status.data?.ready ? "سرویس آنلاین" : "در انتظار سرویس"}
          </Badge>
          <h2>مرکز مدیریت تشخیص</h2>
          <div className="hero-meta">
            <span>
              <Camera size={14} />
              {list.length} دوربین
            </span>
            <span>
              <Activity size={14} />
              Sequence #{status.data?.eventSequence ?? 0}
            </span>
            <span>
              <UsersRound size={14} />
              {people.data?.length ?? 0} شخص
            </span>
          </div>
        </div>
        <div className="hero-orbit">
          <div className="orbit-ring ring-one" />
          <div className="orbit-ring ring-two" />
          <div className="orbit-core">
            <Eye size={26} />
          </div>
        </div>
      </section>
      <div className="stats-grid">
        <Stat
          icon={Camera}
          label="دوربین‌های فعال"
          value={`${running}/${list.length}`}
          detail="دریافت فریم"
          tone="blue"
        />
        <Stat
          icon={Activity}
          label="رخدادهای پایدار"
          value={status.data?.eventSequence ?? 0}
          detail="Event Store"
          tone="purple"
        />
        <Stat
          icon={UsersRound}
          label="افراد مدیریت‌شده"
          value={people.data?.length ?? 0}
          detail="شامل Unknownها"
          tone="green"
        />
        <Stat
          icon={Gauge}
          label="میانگین inference"
          value={
            list.length
              ? `${fmt(list.reduce((sum, item) => sum + item.inferenceMs, 0) / list.length)} ms`
              : "—"
          }
          detail="لحظه‌ای"
          tone="amber"
        />
      </div>
      <section className="panel dashboard-commandbar">
        <div className="commandbar-title">
          <div className="commandbar-icon"><LayoutDashboard size={17} /></div>
          <div>
            <strong>مرکز کنترل دوربین‌ها</strong>
          </div>
        </div>
        <div className="commandbar-actions">
          <Button variant="soft" icon={LayoutDashboard}>نمای شبکه</Button>
          <Button icon={Play} disabled={commandBusy || !list.length} onClick={() => void runForAll("start")}>شروع همه</Button>
          <Button variant="danger" icon={Pause} disabled={commandBusy || !list.length} onClick={() => void runForAll("stop")}>توقف همه</Button>
          <Button variant="ghost" icon={RefreshCw} onClick={() => void cameras.refetch()}>تازه‌سازی</Button>
          <Button variant="ghost" icon={Settings} onClick={() => navigate("/settings")}>تنظیمات</Button>
        </div>
      </section>
      <div className="dashboard-live-layout">
      <section className="panel dashboard-workspace">
        <div className="panel-head">
          <div>
            <h3>{focusedCameraId ? "پیش‌نمایش متمرکز دوربین" : "نمای زندهٔ همهٔ دوربین‌ها"}</h3>
          </div>
          <Button
            variant="soft"
            icon={Settings}
            onClick={() => navigate("/cameras")}
          >
            مدیریت دوربین‌ها
          </Button>
        </div>
        {focusedCameraId ? (
          <CameraFocusWorkspace
            cameraId={focusedCameraId}
            onBack={() => setFocusedCameraId(undefined)}
          />
        ) : (
          <div
            className={`camera-wall count-${Math.min(6, Math.max(1, visibleCameras.length))}`}
          >
            <RecordActionScope key={activeCameraPage}>
            {visibleCameras.map((camera) => (
              <CameraTile
                key={camera.id}
                camera={camera}
                onOpen={() => setFocusedCameraId(camera.id)}
                onEdit={() => navigate(`/cameras?camera=${encodeURIComponent(camera.id)}`)}
                onFullscreen={() => setFocusedCameraId(camera.id)}
              />
            ))}
            {!list.length && (
              <Empty
                icon={Camera}
                title="دوربینی تعریف نشده"
                text="از مدیریت دوربین‌ها اولین منبع تصویر را اضافه کنید."
              />
            )}
            </RecordActionScope>
          </div>
        )}
        {!focusedCameraId && list.length > cameraPageSize && (
          <div className="camera-pagination" aria-label="صفحه‌بندی دوربین‌ها">
            <Button
              variant="ghost"
              icon={ChevronRight}
              disabled={activeCameraPage === 0}
              onClick={() => setCameraPage((current) => Math.max(0, current - 1))}
            >
              قبلی
            </Button>
            <span>
              صفحهٔ {activeCameraPage + 1} از {cameraPageCount} · نمایش {cameraPageStart + 1} تا {cameraPageEnd} از {list.length}
            </span>
            <Button
              variant="ghost"
              icon={ChevronLeft}
              disabled={activeCameraPage >= cameraPageCount - 1}
              onClick={() => setCameraPage((current) => Math.min(cameraPageCount - 1, current + 1))}
            >
              بعدی
            </Button>
          </div>
        )}
      </section>
      <DetectionHistoryPanel
        mode={detectionMode}
        onModeChange={setDetectionMode}
        events={recent}
        profiles={settings.data?.service.historySubscription?.profiles ?? []}
        loading={events.isPending}
        failed={events.isError}
        onOpenHistory={() => navigate(detectionMode === "rejected" ? "/rejected-plates" : `/events?${detectionPanelQuery(detectionMode).slice(1)}`)}
        onOpenEvent={(eventId) => navigate(`${detectionMode === "rejected" ? "/rejected-plates" : "/events"}/${encodeURIComponent(eventId)}`)}
      />
      </div>
      <section className="dashboard-grid dashboard-runtime-grid">
        <section className="panel">
          <div className="panel-head">
            <div>
              <h3>وضعیت runtime</h3>
            </div>
            <CircleGauge size={18} />
          </div>
          <div className="runtime-list">
            {list.slice(0, 5).map((camera) => (
              <div className={`runtime-row ${camera.running ? "is-running" : "is-stopped"}`} key={camera.id}>
                <div>
                  <i
                    className={`status-dot ${camera.running ? "online" : "muted"}`}
                  />
                  <span>{camera.name}</span>
                </div>
                <b>
                  {camera.running
                    ? `${fmt(camera.fps)} FPS · ${fmt(camera.inferenceMs)} ms`
                    : "متوقف"}
                </b>
              </div>
            ))}
            {!list.length && (
              <Empty
                icon={Server}
                title="runtime خالی است"
                text="دوربین فعال ندارید."
              />
            )}
          </div>
        </section>
      </section>
    </>
  );
}
function DetectionHistoryPanel({
  mode,
  onModeChange,
  events,
  profiles,
  loading,
  failed,
  onOpenHistory,
  onOpenEvent,
}: {
  mode: DetectionPanelMode;
  onModeChange: (mode: DetectionPanelMode) => void;
  events: DetectionEvent[];
  profiles: ClientSubscriptionProfile[];
  loading: boolean;
  failed: boolean;
  onOpenHistory: () => void;
  onOpenEvent: (eventId: string) => void;
}) {
  return (
    <section className="panel detection-history-panel" aria-busy={loading}>
      <div className="panel-head">
        <div>
          <h3>پنل تشخیص</h3>
        </div>
        <div className="head-actions">
          <Badge tone={events.length ? "green" : "neutral"}>{events.length} رخداد</Badge>
          <Button variant="ghost" onClick={onOpenHistory}>
            همه <ChevronLeft size={15} />
          </Button>
        </div>
      </div>
      <div className="detection-panel-modes" role="group" aria-label="نمایش پنل تشخیص بر حسب">
        <button type="button" aria-pressed={mode === "scenario"} onClick={() => onModeChange("scenario")}>تریگر ها</button>
        <button type="button" aria-pressed={mode === "processing"} onClick={() => onModeChange("processing")}>پردازش</button>
        <button type="button" aria-pressed={mode === "rejected"} onClick={() => onModeChange("rejected")}>تشخیص نادرست</button>
      </div>
      {!events.length ? (
        <Empty
          icon={Radio}
          title={loading ? "در حال دریافت رخدادها…" : failed ? "دریافت رخدادها ناموفق بود" : mode === "scenario" ? "هنوز سناریویی تکمیل نشده" : "هنوز تشخیصی ثبت نشده"}
          text={failed ? "اتصال به سرویس را بررسی کنید." : undefined}
        />
      ) : (
        <DetectionHistoryCards events={events} profiles={profiles} onOpenEvent={onOpenEvent} />
      )}
    </section>
  );
}
function CameraTile({
  camera,
  onOpen,
  onEdit,
  onFullscreen,
}: {
  camera: CameraStatus;
  onOpen: () => void;
  onEdit: () => void;
  onFullscreen: () => void;
}) {
  const action = useCameraAction();
  const running = camera.enabled !== false && camera.running;
  return (
    <article className={`camera-tile ${running ? "camera-running" : "camera-stopped"}`}>
      <button className="camera-tile-open" onClick={onOpen} aria-label={`باز کردن ${camera.name}`}>
        <CompositeWebRtcStream
          cameraId={camera.id}
          enabled={running}
          className="camera-live-video"
        />
      </button>
      <div className="camera-tile-toolbar">
        <span className="camera-tile-status">
          <i className={`status-dot ${running ? "online" : "warning"}`} />
          {running ? "در حال دریافت" : "متوقف"}
        </span>
        <div>
          <button
            className="camera-control-button"
            title={running ? "توقف دوربین" : "شروع دوربین"}
            disabled={action.isPending}
            onClick={() => action.mutate({ id: camera.id, action: running ? "stop" : "start" })}
          >
            {running ? <Pause size={14} /> : <Play size={14} />}
          </button>
          <RecordActions id={camera.id} label={camera.name}>
            <Button variant="soft" icon={Pencil} onClick={onEdit}>ویرایش دوربین</Button>
          </RecordActions>
          <button className="camera-control-button" title="نمای تمام‌صفحه و ROI" onClick={onFullscreen}>
            <Maximize2 size={14} />
          </button>
        </div>
      </div>
      <div className="camera-tile-shade">
        <div>
          <b>{camera.name}</b>
          <span>{running ? `${fmt(camera.fps)} FPS · ${camera.width || "—"}×${camera.height || "—"}` : "منبع متوقف است"}</span>
        </div>
        <Badge tone={running ? "green" : "amber"}>{running ? "فعال" : "متوقف"}</Badge>
      </div>
    </article>
  );
}
function CameraFocusWorkspace({
  cameraId,
  onBack,
}: {
  cameraId: string;
  onBack: () => void;
}) {
  const confirmDelete = useConfirmDelete();
  const detail = useCamera(cameraId);
  const statuses = useCameras();
  const action = useCameraAction();
  const mutation = useCameraMutation();
  const [draft, setDraft] = useState<CameraSettings>();
  const [activeRoi, setActiveRoi] = useState<string>();
  const [roiMode, setRoiMode] = useState<"view" | "edit" | "new">("view");
  const [roiDraft, setRoiDraft] = useState<NamedRoi>();
  const [saveError, setSaveError] = useState("");
  useEffect(() => {
    if (!detail.data) return;
    const next = normalizeCameraSettings(detail.data);
    setDraft(next);
    setActiveRoi(next.rois[0]?.id);
    setRoiMode("view");
    setRoiDraft(undefined);
    setSaveError("");
  }, [detail.data]);
  if (detail.isLoading || !draft) return <Loading label="در حال آماده‌سازی تصویر دوربین..." />;
  const status = statuses.data?.find((item) => item.id === cameraId);
  const roi = draft.rois.find((item) => item.id === activeRoi);
  const displayedRoi = roiMode === "view" ? roi : roiDraft;
  const beginEdit = () => {
    if (!roi) return;
    setRoiDraft(clone(roi));
    setSaveError("");
    setRoiMode("edit");
  };
  const beginNew = () => {
    const next: NamedRoi = {
      id: newId(),
      name: `ROI ${draft.rois.length + 1}`,
      enabled: true,
      points: [],
      processing: [],
      processingMode: "Sequential",
    };
    setRoiDraft(next);
    setSaveError("");
    setRoiMode("new");
  };
  const saveRoi = () => {
    if (!roiDraft) return;
    if (roiDraft.points.length < 3) {
      setSaveError("برای ذخیرهٔ ROI حداقل سه نقطه روی تصویر مشخص کنید.");
      return;
    }
    const rois = roiMode === "new"
      ? [...draft.rois, roiDraft]
      : draft.rois.map((item) => (item.id === roiDraft.id ? roiDraft : item));
    const nextDraft = { ...draft, rois };
    const payload = prepareCameraForSave(nextDraft);
    const errors = validateCameraDraft(payload, detail.data?.reconnectDelaySec);
    if (errors.length) {
      setSaveError(errors.join(" "));
      return;
    }
    setDraft(nextDraft);
    setActiveRoi(roiDraft.id);
    setRoiDraft(undefined);
    setRoiMode("view");
    setSaveError("");
    mutation.mutate(payload);
  };
  const cancelRoi = () => {
    setRoiDraft(undefined);
    setRoiMode("view");
    setSaveError("");
  };
  const removeRoi = async () => {
    if (!roi || !await confirmDelete(`ROI «${roi.name}» حذف شود؟`)) return;
    const rois = draft.rois.filter((item) => item.id !== roi.id);
    setDraft({ ...draft, rois });
    setActiveRoi(rois[0]?.id);
    setSaveError("");
  };
  const updateRoiDraft = (points: RoiPoint[]) => {
    if (roiDraft) setRoiDraft({ ...roiDraft, points });
  };
  const save = () => {
    const payload = prepareCameraForSave(draft);
    const errors = validateCameraDraft(payload, detail.data?.reconnectDelaySec);
    if (errors.length) {
      setSaveError(errors.join(" "));
      return;
    }
    setSaveError("");
    mutation.mutate(payload);
  };
  return (
    <section className="camera-focus-view">
      <div className="camera-focus-head">
        <button className="button soft focus-back-button" onClick={onBack} title="بازگشت به همهٔ دوربین‌ها">
          <ChevronLeft size={16} /> بازگشت به همهٔ دوربین‌ها
        </button>
        <div className="camera-focus-title">
          <strong>{draft.name}</strong>
          <span><i className={`status-dot ${status?.running ? "online" : "warning"}`} />{status?.running ? "در حال دریافت" : "متوقف"}</span>
        </div>
        <ActionBar>
          {status?.running ? (
            <Button variant="soft" icon={Pause} onClick={() => action.mutate({ id: cameraId, action: "stop" })}>توقف</Button>
          ) : (
            <Button variant="soft" icon={Play} onClick={() => action.mutate({ id: cameraId, action: "start" })}>شروع</Button>
          )}
          <Button icon={Save} disabled={mutation.isPending || roiMode !== "view"} onClick={save}>{mutation.isPending ? "در حال ذخیره..." : "ذخیره تنظیمات"}</Button>
        </ActionBar>
      </div>
      {saveError && <div className="fullscreen-error"><AlertTriangle size={15} />{saveError}</div>}
      <div className="camera-focus-canvas">
        <RoiCanvas
          cameraId={cameraId}
          roi={displayedRoi}
          className="camera-focus-roi"
          live={Boolean(status?.running)}
          editable={roiMode !== "view"}
          onChange={updateRoiDraft}
        />
      </div>
      <div className="camera-focus-footer">
        <div className="focus-roi-tabs">
          {draft.rois.map((item) => (
            <button key={item.id} disabled={roiMode !== "view"} className={item.id === roi?.id ? "active" : ""} onClick={() => setActiveRoi(item.id)}>
              <i className={`status-dot ${item.enabled ? "online" : "muted"}`} />
              <span>{item.name}</span>
              <small>{item.points.length} نقطه</small>
            </button>
          ))}
          {!draft.rois.length && <span className="focus-no-roi">ROI تعریف نشده است.</span>}
        </div>
        <ActionBar>
          {roiMode === "view" ? (
            <>
              <Button variant="soft" icon={Pencil} disabled={!roi} onClick={beginEdit}>ویرایش ROI</Button>
              <Button variant="soft" icon={Plus} onClick={beginNew}>ROI جدید</Button>
              <Button variant="danger" icon={Trash2} disabled={!roi} onClick={removeRoi}>حذف ROI</Button>

            </>
          ) : (
            <>
              <Button icon={Save} onClick={saveRoi}>ذخیره ROI</Button>
              <Button variant="ghost" onClick={cancelRoi}>لغو</Button>

            </>
          )}
        </ActionBar>
      </div>
    </section>
  );
}
function CameraFullscreen({
  cameraId,
  onClose,
}: {
  cameraId: string;
  onClose: () => void;
}) {
  const confirmDelete = useConfirmDelete();
  const detail = useCamera(cameraId);
  const statuses = useCameras();
  const action = useCameraAction();
  const mutation = useCameraMutation();
  const [draft, setDraft] = useState<CameraSettings>();
  const [activeRoi, setActiveRoi] = useState<string>();
  const [saveError, setSaveError] = useState("");
  useEffect(() => {
    if (!detail.data) return;
    const next = normalizeCameraSettings(detail.data);
    setDraft(next);
    setActiveRoi(next.rois[0]?.id);
    setSaveError("");
  }, [detail.data]);
  if (detail.isLoading || !draft) {
    return (
      <div className="modal-backdrop camera-fullscreen-backdrop">
        <section className="camera-fullscreen loading-shell">
          <Loading label="در حال آماده‌سازی نمای کامل دوربین..." />
        </section>
      </div>
    );
  }
  const status = statuses.data?.find((item) => item.id === cameraId);
  const roi = draft.rois.find((item) => item.id === activeRoi);
  const addRoi = () => {
    const next: NamedRoi = {
      id: newId(),
      name: `ROI ${draft.rois.length + 1}`,
      enabled: true,
      points: [
        { x: 0.05, y: 0.05 },
        { x: 0.95, y: 0.05 },
        { x: 0.95, y: 0.95 },
        { x: 0.05, y: 0.95 },
      ],
      processing: [],
      processingMode: "Sequential",
    };
    setDraft({ ...draft, rois: [...draft.rois, next] });
    setActiveRoi(next.id);
  };
  const removeRoi = async () => {
    if (!roi || !await confirmDelete(`ROI «${roi.name}» حذف شود؟`)) return;
    const rois = draft.rois.filter((item) => item.id !== roi.id);
    setDraft({ ...draft, rois });
    setActiveRoi(rois[0]?.id);
  };
  const updateRoi = (next: NamedRoi) =>
    setDraft({
      ...draft,
      rois: draft.rois.map((item) => (item.id === next.id ? next : item)),
    });
  const save = () => {
    const payload = prepareCameraForSave(draft);
    const errors = validateCameraDraft(payload, detail.data?.reconnectDelaySec);
    if (errors.length) {
      setSaveError(errors.join(" "));
      return;
    }
    setSaveError("");
    mutation.mutate(payload, { onSuccess: onClose });
  };
  return (
    <div className="modal-backdrop camera-fullscreen-backdrop">
      <section className="camera-fullscreen" aria-label="نمای تمام‌صفحه دوربین"><ActionBarProvider>
        <header className="camera-fullscreen-head">
          <div className="camera-fullscreen-title">
            <div className="camera-title-icon"><Camera size={22} /></div>
            <div>
              <div className="title-row">
                <h2>{draft.name}</h2>
                <Badge tone={status?.running ? "green" : "amber"}>
                  {status?.running ? "در حال دریافت" : "متوقف"}
                </Badge>
              </div>
            </div>
          </div>
          <div className="title-actions">
            {status?.running ? (
              <Button variant="soft" icon={Pause} onClick={() => action.mutate({ id: cameraId, action: "stop" })}>
                توقف
              </Button>
            ) : (
              <Button variant="soft" icon={Play} onClick={() => action.mutate({ id: cameraId, action: "start" })}>
                شروع
              </Button>
            )}
            <ActionBar><Button icon={Save} disabled={mutation.isPending} onClick={save}>
              {mutation.isPending ? "در حال ذخیره..." : "ذخیره ROI"}
            </Button></ActionBar>
            <button className="icon-button fullscreen-close" onClick={onClose} title="بستن نمای کامل">
              <Minimize2 size={18} />
            </button>
          </div>
        </header>
        {saveError && <div className="fullscreen-error"><AlertTriangle size={15} />{saveError}</div>}
        <div className="camera-fullscreen-body">
          <div className="fullscreen-camera-stage">
            <RoiCanvas
              cameraId={cameraId}
              roi={roi}
              className="fullscreen-roi"
              live={Boolean(status?.running && draft.enabled !== false)}
              enabled={draft.enabled !== false}
              onChange={(points) => roi && updateRoi({ ...roi, points })}
            />
          </div>
          <aside className="fullscreen-inspector">
            <div className="inspector-heading">
              <div>
                <small>کنترل دوربین</small>
                <h3>وضعیت و ROI</h3>
              </div>
              <Badge tone={status?.running ? "green" : "amber"}>{status?.processingState ?? "—"}</Badge>
            </div>
            <div className="fullscreen-runtime-grid">
              <div><small>FPS</small><b>{fmt(status?.fps)}</b></div>
              <div><small>Inference</small><b>{fmt(status?.inferenceMs)} ms</b></div>
              <div><small>فریم ورودی</small><b>{status?.width || "—"}×{status?.height || "—"}</b></div>
              <div><small>ROI فعال</small><b>{draft.rois.filter((item) => item.enabled).length}</b></div>
            </div>
            <div className="fullscreen-roi-toolbar">
              <div>
                <h4>ناحیه‌های تشخیص</h4>

              </div>
              <ActionBar><Button variant="soft" icon={Plus} onClick={addRoi}>ROI جدید</Button></ActionBar>
            </div>
            <div className="fullscreen-roi-list">
              {draft.rois.map((item) => (
                <button
                  key={item.id}
                  className={item.id === roi?.id ? "active" : ""}
                  onClick={() => setActiveRoi(item.id)}
                >
                  <i className={`status-dot ${item.enabled ? "online" : "muted"}`} />
                  <span><b>{item.name}</b><small>{item.points.length} نقطه · {item.processing.length} task</small></span>
                  <ChevronLeft size={14} />
                </button>
              ))}
              {!draft.rois.length && <Empty icon={Database} title="ROI وجود ندارد" text="برای شروع ROI جدید بسازید." />}
            </div>
            <div className="fullscreen-actions">
              <ActionBar><Button variant="danger" icon={Trash2} disabled={!roi} onClick={removeRoi}>حذف ROI انتخاب‌شده</Button></ActionBar>

            </div>
          </aside>
        </div>
      <ActionBarOutlet /></ActionBarProvider></section>
    </div>
  );
}
function SnapshotImage({
  cameraId,
  alt,
  enabled = true,
  className,
  refreshKey,
  refreshDelayMs = 400,
}: {
  cameraId: string;
  alt: string;
  enabled?: boolean;
  className?: string;
  refreshKey?: number;
  refreshDelayMs?: number;
}) {
  const [src, setSrc] = useState(() => (enabled ? api.snapshotUrl(cameraId) : ""));
  const timer = useRef<number>();
  const pageVisible = usePageVisible();
  const active = enabled && pageVisible;
  useEffect(() => {
    if (timer.current) window.clearTimeout(timer.current);
    if (!active) {
      if (!enabled) setSrc("");
      return () => undefined;
    }
    setSrc(api.snapshotUrl(cameraId));
    return () => {
      if (timer.current) window.clearTimeout(timer.current);
    };
  }, [active, cameraId, refreshKey]);
  const schedule = () => {
    if (!active) return;
    if (timer.current) window.clearTimeout(timer.current);
    timer.current = window.setTimeout(
      () => setSrc(api.snapshotUrl(cameraId)),
      refreshDelayMs,
    );
  };
  return (
    <img
      className={className}
      src={src || undefined}
      alt={alt}
      onLoad={schedule}
      onError={() => {
        if (!active) return;
        if (timer.current) window.clearTimeout(timer.current);
        timer.current = window.setTimeout(
          () => setSrc(api.snapshotUrl(cameraId)),
          500,
        );
      }}
    />
  );
}

function usePageVisible() {
  const [visible, setVisible] = useState(
    () => typeof document === "undefined" || document.visibilityState === "visible",
  );
  useEffect(() => {
    const update = () => setVisible(document.visibilityState === "visible");
    document.addEventListener("visibilitychange", update);
    return () => document.removeEventListener("visibilitychange", update);
  }, []);
  return visible;
}

function Cameras() {
  const list = useCameras();
  const [searchParams] = useSearchParams();
  const [selectedId, setSelectedId] = useState<string>(() => searchParams.get("camera") ?? "");
  const [createOpen, setCreateOpen] = useState(false);
  const [filter, setFilter] = useState("");
  useEffect(() => {
    const fromUrl = searchParams.get("camera");
    if (fromUrl) setSelectedId(fromUrl);
  }, [searchParams]);
  const create = useMutation({
    mutationFn: (body: Partial<CameraSettings>) => api.createCamera(body),
    onSuccess: (camera) => {
      setSelectedId(camera.id);
      setCreateOpen(false);
      void list.refetch();
    },
  });
  const filtered =
    list.data?.filter((item) =>
      item.name.toLocaleLowerCase().includes(filter.toLocaleLowerCase()),
    ) ?? [];
  return (
    <>
      <PageHead
        title="دوربین‌ها و تشخیص"
        action={
          <ActionBar active={!createOpen}><Button icon={Plus} onClick={() => { create.reset(); setCreateOpen(true); }}>
            افزودن دوربین
          </Button></ActionBar>
        }
      />
      {createOpen && (
        <CreateCamera
          onCancel={() => setCreateOpen(false)}
          onCreate={(body) => create.mutate(body)}
          pending={create.isPending}
          failed={create.isError}
        />
      )}
      {createOpen ? null : (
        <div className="camera-layout">
          <aside className="camera-list panel">
            <div className="panel-head compact">
              <div>
                <h3>دوربین‌ها</h3>
                <span>{filtered.length} منبع تصویر</span>
              </div>
              <Search size={16} />
            </div>
            <div className="list-filter">
              <Search size={14} />
              <input
                value={filter}
                onChange={(e) => setFilter(e.target.value)}
                placeholder="جست‌وجوی دوربین"
              />
            </div>
            {filtered.map((camera) => (
              <button
                className={`camera-list-item ${selectedId === camera.id ? "selected" : ""} ${camera.running ? "is-running" : "is-stopped"}`}
                key={camera.id}
                onClick={() => setSelectedId(camera.id)}
              >
                <div className="camera-list-icon">
                  <Camera size={18} />
                </div>
                <div>
                  <b>{camera.name}</b>
                  <span>
                    {camera.enabled === false
                      ? "غیرفعال"
                      : camera.running
                      ? `${fmt(camera.fps)} FPS · ${fmt(camera.inferenceMs)} ms`
                      : "متوقف"}
                  </span>
                </div>
                <span
                  className={`status-dot ${camera.enabled === false ? "muted" : camera.running ? "online" : "muted"}`}
                />
              </button>
            ))}
            {!filtered.length && (
              <Empty
                icon={Camera}
                title="بدون دوربین"
                text="برای شروع یک منبع تصویر اضافه کنید."
              />
            )}
          </aside>
          <section className="camera-editor">
            {selectedId ? (
              <CameraEditor key={selectedId} id={selectedId} />
            ) : (
              <div className="panel editor-placeholder">
                <Camera size={35} />
                <b>یک دوربین را انتخاب کنید</b>

              </div>
            )}
          </section>
        </div>
      )}
    </>
  );
}
function CreateCamera({
  onCancel,
  onCreate,
  pending,
  failed,
}: {
  onCancel: () => void;
  onCreate: (body: Partial<CameraSettings>) => void;
  pending: boolean;
  failed: boolean;
}) {
  const [name, setName] = useState("Camera 1");
  const [cameraCode, setCameraCode] = useState("");
  const [sourceUrl, setSourceUrl] = useState("");
  const [transport, setTransport] = useState("TCP");
  const [enabled, setEnabled] = useState(true);
  const [reconnectDelaySec, setReconnectDelaySec] = useState(3);
  const { language } = useLanguage();
  return (
    <section className="panel create-card">
      <div className="panel-head">
        <div>
          <h3>افزودن دوربین</h3>
        </div>
      </div>
      <div className="form-grid">
        <CameraPropertyFields name={name} cameraCode={cameraCode} enabled={enabled} reconnectDelaySec={reconnectDelaySec}
          onName={setName} onCameraCode={setCameraCode} onEnabled={setEnabled} onReconnectDelay={setReconnectDelaySec} />
        <CameraSourceFields sourceUrl={sourceUrl} transport={transport} onSource={setSourceUrl} onTransport={setTransport} />
        {failed && <span className="camera-source-status" role="alert" translate="no">{language === "fa" ? "دوربین ذخیره نشد." : "Could not save the camera."}</span>}
      </div>
      <ActionBar>
        <Button variant="ghost" onClick={onCancel}>
          انصراف
        </Button>
        <Button
          icon={Plus}
          disabled={pending || !name.trim() || !sourceUrl.trim() || !validReconnectDelay(reconnectDelaySec)}
          onClick={() => onCreate({ name: name.trim(), cameraCode: cameraCode.trim(), sourceUrl, transport, enabled, reconnectDelaySec })}
        >
          ساخت دوربین
        </Button>
      </ActionBar>
    </section>
  );
}

function CameraEditor({ id }: { id: string }) {
  const confirmDelete = useConfirmDelete();
  const detail = useCamera(id);
  const statuses = useCameras();
  const serviceStatus = useServiceStatus();
  const mutation = useCameraMutation();
  const action = useCameraAction();
  const client = useQueryClient();
  const navigate = useNavigate();
  const deleteMutation = useMutation({
    mutationFn: () => api.deleteCamera(id),
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: keys.cameras });
      void client.invalidateQueries({ queryKey: keys.settings });
      void client.removeQueries({ queryKey: ["camera", id] });
      navigate("/cameras");
    },
  });
  const models = useModels();
  const [draft, setDraft] = useState<CameraSettings>();
  const [tab, setTab] = useState<"preview" | "general" | "processing">(
    "preview",
  );
  const [generalOpened, setGeneralOpened] = useState(false);
  const [activeRoi, setActiveRoi] = useState<string>();
  const [saveError, setSaveError] = useState("");
  useEffect(() => {
    if (detail.data) {
      const next = normalizeCameraSettings(detail.data);
      setDraft(next);
      setActiveRoi(next.rois?.[0]?.id);
      setSaveError("");
    }
  }, [detail.data]);
  if (detail.isLoading || !draft) return <Loading />;
  const status = statuses.data?.find((item) => item.id === id);
  const roi = draft.rois.find((item) => item.id === activeRoi);
  const update = (key: string, value: unknown) =>
    setDraft({ ...draft, [key]: value });
  const updateRoi = (next: NamedRoi) =>
    setDraft({
      ...draft,
      rois: draft.rois.map((item) => (item.id === next.id ? next : item)),
    });
  const addRoi = () => {
    const next: NamedRoi = {
      id: newId(),
      name: `ROI ${draft.rois.length + 1}`,
      enabled: true,
      points: [
        { x: 0.05, y: 0.05 },
        { x: 0.95, y: 0.05 },
        { x: 0.95, y: 0.95 },
        { x: 0.05, y: 0.95 },
      ],
      processing: [],
      processingMode: "Sequential",
    };
    setDraft({ ...draft, rois: [...draft.rois, next] });
    setActiveRoi(next.id);
  };
  const removeRoi = async () => {
    if (!roi || !await confirmDelete(`ROI «${roi.name}» حذف شود؟`)) return;
    const rois = draft.rois.filter((item) => item.id !== roi.id);
    setDraft({ ...draft, rois });
    setActiveRoi(rois[0]?.id);
  };
  const addTask = (type = "Plate") => {
    if (!roi) return;
    const face = type.toLocaleLowerCase() === "face";
    const palm = type.toLocaleLowerCase() === "palm";
    const task: ProcessingTask = {
      id: newId(),
      type: face ? "Face" : palm ? "Palm" : "Plate",
      name: face ? "Face detection" : palm ? "Palm detection" : "Plate detection",
      enabled: true,
      maxFps: face ? draft.faceMaxFps : palm ? 10 : draft.maxFps,
      threads: draft.threads,
      options: face
        ? {
            modelFile: draft.faceModelFile,
            inputSize: draft.faceInputSize,
            preprocessing: draft.facePreprocessing,
            confidence: draft.faceConfidence,
            recordConfidence: draft.faceRecordConfidence,
            recognitionEnabled: draft.faceRecognitionEnabled,
            recognitionModelFile: draft.faceRecognitionModelFile,
            recognitionThreshold: draft.faceRecognitionThreshold,
            matchIou: draft.faceMatchIou,
            trackMaxMisses: draft.faceTrackMaxMisses,
            nmsThreshold: draft.faceNmsThreshold,
            topK: draft.faceTopK,
            unknownMatchThreshold: draft.faceUnknownMatchThreshold,
            eventCooldownSeconds: draft.faceEventCooldownSeconds,
          }
        : palm
          ? {
              detectorModelFile: "palm_blazepalm_full.onnx",
              detectorInputSize: 192,
              detectionConfidence: 0.55,
              nmsIoU: 0.30,
              maxHands: 2,
              recognitionModelFile: "palm_ccnet.onnx",
              recognitionInputSize: 128,
              recognitionEnabled: true,
              recognitionThreshold: 0.55,
              unknownMatchThreshold: 0.35,
              recordConfidence: 0.55,
              matchIou: 0.25,
              trackMaxMisses: 10,
              eventCooldownSeconds: 60,
            }
        : {
            modelFile: draft.modelFile,
            inputSize: draft.inputSize,
            preprocessing: draft.platePreprocessing,
            supplementaryOcr: true,
            confidence: draft.confidence,
            nmsIoU: draft.nmsIoU,
            trackMaxMisses: draft.trackMaxMisses,
          },
    };
    updateRoi({ ...roi, processing: [...roi.processing, task] });
  };
  const profile = (name: "weak" | "balanced" | "high") => {
    const p =
      name === "weak"
        ? {
            fps: 5,
            threads: 1,
            active: 5,
            idle: 2,
            faceSize: 320,
            topK: 1000,
          }
        : name === "high"
          ? {
              fps: 15,
              threads: 4,
              active: 15,
              idle: 4,
              faceSize: 480,
              topK: 5000,
            }
          : {
              fps: 8,
              threads: 2,
              active: 8,
              idle: 0,
              faceSize: 416,
              topK: 3000,
            };
    const rois = draft.rois.map((current) => ({
      ...current,
      processing: current.processing.map((task) => ({
        ...task,
        maxFps: p.fps,
        threads: p.threads,
        options: {
          ...task.options,
          ...(task.type.toLocaleLowerCase() === "face"
            ? { inputSize: p.faceSize, topK: p.topK }
            : { inputSize: p.faceSize }),
        },
      })),
    }));
    setDraft({
      ...draft,
      maxFps: p.fps,
      faceMaxFps: p.fps,
      threads: p.threads,
      activeDetectionFps: p.active,
      idleDetectionFps: p.idle,
      rois,
    });
  };
  const save = () => {
    const payload = prepareCameraForSave(draft);
    const errors = validateCameraDraft(payload, detail.data?.reconnectDelaySec);
    if (errors.length) {
      setSaveError(errors.join(" "));
      return;
    }
    setSaveError("");
    mutation.mutate(payload);
  };
  return (
    <div className="editor-stack">
      <section className="panel editor-title">
        <div className="editor-title-main">
          <div className="camera-title-icon">
            <Camera size={24} />
          </div>
          <div>
            <div className="title-row">
              <h2>{draft.name}</h2>
              <Badge tone={status?.enabled === false ? "amber" : status?.running ? "green" : "neutral"}>
                {status?.enabled === false ? "غیرفعال" : status?.running ? "در حال کار" : "متوقف"}
              </Badge>
            </div>
          </div>
        </div>
        <ActionBar>
          {status?.enabled === false ? null : status?.running ? (
            <Button
              variant="soft"
              icon={Pause}
              onClick={() => action.mutate({ id, action: "stop" })}
            >
              توقف
            </Button>
          ) : (
            <Button
              variant="soft"
              icon={Play}
              onClick={() => action.mutate({ id, action: "start" })}
            >
              شروع
            </Button>
          )}
          <Button icon={Save} disabled={mutation.isPending} onClick={save}>
            {mutation.isPending ? "در حال ذخیره..." : "ذخیره تغییرات"}
          </Button>
          <Button
            variant="danger"
            icon={Trash2}
            disabled={deleteMutation.isPending}
            onClick={async () => {
              if (await confirmDelete(`دوربین «${draft.name}» حذف شود؟`)) deleteMutation.mutate();
            }}
          >
            حذف دوربین
          </Button>
        </ActionBar>
      </section>
      {serviceStatus.data && !serviceStatus.data.license.isValid && (
        <div className="error-box">
          <AlertTriangle size={19} />
          <div>
            <b>پردازش runtime فعال نیست</b>
            <span>
              {serviceStatus.data.license.message}؛ ROI و task ذخیره می‌شوند اما
              تا رفع این وضعیت inference اجرا نمی‌شود.
            </span>
          </div>
        </div>
      )}
      {(saveError || mutation.error) && (
        <div className="error-box">
          <AlertTriangle size={19} />
          <div>
            <b>تنظیمات ذخیره نشد</b>
            <span>
              {saveError ||
                (mutation.error instanceof Error
                  ? mutation.error.message
                  : "خطای نامشخص")}
            </span>
          </div>
        </div>
      )}
      <div className="tab-bar">
        <button
          className={tab === "preview" ? "active" : ""}
          onClick={() => setTab("preview")}
        >
          <Video size={16} />
          پیش‌نمایش و Drawing
        </button>
        <button
          className={tab === "general" ? "active" : ""}
          onClick={() => { setGeneralOpened(true); setTab("general"); }}
        >
          <SlidersHorizontal size={16} />
          مشخصات دوربین
        </button>
        <button
          className={tab === "processing" ? "active" : ""}
          onClick={() => setTab("processing")}
        >
          <Settings size={16} />
          پردازش‌ها
        </button>
      </div>
      {tab === "preview" && (
        <div className="preview-grid">
          <section className="panel live-panel">
            <div className="panel-head compact">
              <div>
                <h3>
                  {status?.canWhep
                    ? "پخش زندهٔ کم‌تأخیر"
                    : "آخرین فریم کامپوزیت‌شده"}
                </h3>
              </div>
              <Badge tone={status?.running ? "green" : "amber"}>
                {status?.sourceState ?? "—"}
              </Badge>
            </div>
            <RoiCanvas
              cameraId={id}
              roi={roi}
              live={Boolean(status?.running && status.canWhep && draft.enabled !== false)}
              enabled={draft.enabled !== false}
              onChange={(next) => roi && updateRoi({ ...roi, points: next })}
            />
            <div className="preview-toolbar">
              <ActionBar><Button variant="soft" icon={Plus} onClick={addRoi}>
                ROI جدید
              </Button></ActionBar>
              <ActionBar><Button
                variant="danger"
                icon={Trash2}
                disabled={!roi}
                onClick={removeRoi}
              >
                حذف ROI
              </Button></ActionBar>
              <span>
                {roi
                  ? `ROI فعال: ${roi.name} · ${roi.points.length} نقطه`
                  : "ROI انتخاب نشده"}
              </span>
            </div>
          </section>
          <RuntimePanel status={status} />
        </div>
      )}
      {generalOpened && <div hidden={tab !== "general"}>
        <ActionVisibility active={tab === "general"}><CameraProperties
          key={detail.data?.sourceUrl}
          active={tab === "general"}
          draft={draft}
          update={update}
        /></ActionVisibility>
      </div>}
      {tab === "processing" && (
        <>
        <ProcessingSettings
          draft={draft}
          roi={roi}
          setActiveRoi={setActiveRoi}
          updateRoi={updateRoi}
          update={update}
          models={models.data ?? []}
          addTask={addTask}
          addRoi={addRoi}
          removeRoi={removeRoi}
        />
        <CameraProcessingOptions draft={draft} update={update} profile={profile} models={models.data ?? []} />
        </>
      )}
    </div>
  );
}
function RuntimePanel({ status }: { status?: CameraStatus }) {
  return (
    <section className="panel quick-panel">
      <div className="panel-head compact">
        <div>
          <h3>وضعیت لحظه‌ای</h3>
        </div>
        <Activity size={17} />
      </div>
      <div className="runtime-list">
        <RuntimeRow
          label="نرخ دریافت"
          value={`${fmt(status?.fps)} FPS`}
          icon={Activity}
        />
        <RuntimeRow
          label="زمان inference"
          value={`${fmt(status?.inferenceMs)} ms`}
          icon={Gauge}
        />
        <RuntimeRow
          label="رزولوشن"
          value={status?.width ? `${status.width}×${status.height}` : "—"}
          icon={Video}
        />
        <RuntimeRow
          label="ROI / task"
          value={`${status?.configuredRoiCount ?? 0} / ${status?.configuredTaskCount ?? 0}`}
          icon={SlidersHorizontal}
        />
        <RuntimeRow
          label="pipeline فعال"
          value={`${status?.activePipelineCount ?? 0} · ${status?.processingState ?? "—"}`}
          icon={CheckCircle2}
        />
        <RuntimeRow
          label="Dropped frames"
          value={status?.droppedFrames ?? 0}
          icon={AlertTriangle}
        />
      </div>
    </section>
  );
}
function RuntimeRow({
  icon: Icon,
  label,
  value,
}: {
  icon: typeof Activity;
  label: string;
  value: React.ReactNode;
}) {
  return (
    <div className="runtime-row">
      <div>
        <Icon size={15} />
        <span>{label}</span>
      </div>
      <b>{value}</b>
    </div>
  );
}

function useLiveOverlay(cameraId: string, enabled: boolean, pollDelayMs = 180) {
  const [overlay, setOverlay] = useState<LiveOverlaySnapshot>();
  useEffect(() => {
    let stopped = false;
    let timer: number | undefined;
    if (!enabled || !cameraId) {
      setOverlay(undefined);
      return () => undefined;
    }

    const poll = async () => {
      try {
        const next = await api.overlay(cameraId);
        if (!stopped) setOverlay(next);
      } catch {
        // The raw video must remain available even when the overlay endpoint
        // is temporarily unavailable.
      } finally {
        if (!stopped) timer = window.setTimeout(() => void poll(), pollDelayMs);
      }
    };
    void poll();
    return () => {
      stopped = true;
      if (timer) window.clearTimeout(timer);
    };
  }, [cameraId, enabled, pollDelayMs]);
  return overlay;
}

function overlayColor(item: LiveOverlayDetection) {
  return item.accepted ? "#43e37b" : "#ff5264";
}

function LiveOverlaySvg({ overlay }: { overlay?: LiveOverlaySnapshot }) {
  if (!overlay || overlay.width <= 0 || overlay.height <= 0) return null;
  const pointString = (points: { x: number; y: number }[]) =>
    points.map((point) => `${point.x},${point.y}`).join(" ");
  const fontSize = Math.max(12, Math.min(24, overlay.width / 90));

  return (
    <svg
      className="live-overlay-svg"
      viewBox={`0 0 ${overlay.width} ${overlay.height}`}
      preserveAspectRatio="none"
      aria-hidden="true"
    >
      {overlay.rois.map((roi) => (
        <g key={`roi-${roi.id}`}>
          <polygon
            points={pointString(
              roi.points.map((point) => ({
                x: point.x * overlay.width,
                y: point.y * overlay.height,
              })),
            )}
            fill="none"
            stroke="#ffb400"
            strokeWidth={Math.max(2, overlay.width / 900)}
          />
          {roi.points[0] && (
            <text
              x={roi.points[0].x * overlay.width}
              y={roi.points[0].y * overlay.height}
              fill="#ffb400"
              fontSize={fontSize * 0.78}
              paintOrder="stroke"
              stroke="#111"
              strokeWidth="4"
            >
              {roi.name}
            </text>
          )}
        </g>
      ))}
      {(overlay.motionRois ?? []).map((roi) => (
        <polygon
          key={`motion-roi-${roi.id}`}
          points={pointString(
            roi.points.map((point) => ({
              x: point.x * overlay.width,
              y: point.y * overlay.height,
            })),
          )}
          fill="none"
          stroke="#ffbe00"
          strokeWidth={Math.max(1.5, overlay.width / 900)}
          strokeDasharray="10 8"
          strokeLinecap="round"
        />
      ))}
      {overlay.processingOverlays.map((item, index) => {
        const color = `rgb(${item.red} ${item.green} ${item.blue})`;
        const common = {
          stroke: color,
          strokeWidth: item.thickness,
          fill: item.filled ? color : "none",
        };
        if (item.kind === "Rectangle") {
          return (
            <rect
              key={`primitive-${index}`}
              x={item.bounds.x}
              y={item.bounds.y}
              width={item.bounds.width}
              height={item.bounds.height}
              {...common}
            />
          );
        }
        if (item.kind === "Circle" && item.points[0]) {
          return (
            <circle
              key={`primitive-${index}`}
              cx={item.points[0].x}
              cy={item.points[0].y}
              r={item.radius}
              {...common}
            />
          );
        }
        if (item.kind === "Points") {
          return item.points.map((point, pointIndex) => (
            <circle
              key={`primitive-${index}-${pointIndex}`}
              cx={point.x}
              cy={point.y}
              r={item.radius}
              fill={color}
            />
          ));
        }
        return (
          <polyline
            key={`primitive-${index}`}
            points={pointString(item.points)}
            {...common}
            fill={item.kind === "Polygon" && item.filled ? color : "none"}
          />
        );
      })}
      {overlay.detections.map((item, index) => {
        const color = overlayColor(item);
        const label = `${item.text || item.label}${item.trackId != null ? ` #${item.trackId}` : ""} ${Math.round(item.confidence * 100)}%`;
        const textY = item.bounds.y + item.bounds.height + fontSize + 3 > overlay.height
          ? Math.max(fontSize, item.bounds.y - 4)
          : item.bounds.y + item.bounds.height + fontSize;
        return (
          <g key={`detection-${index}`}>
            <rect
              x={item.bounds.x}
              y={item.bounds.y}
              width={Math.max(1, item.bounds.width)}
              height={Math.max(1, item.bounds.height)}
              fill="none"
              stroke={color}
              strokeWidth={Math.max(2, overlay.width / 700)}
            />
            <text
              x={item.bounds.x}
              y={textY}
              fill={color}
              fontSize={fontSize}
              fontWeight="700"
              paintOrder="stroke"
              stroke="#050c15"
              strokeWidth="5"
            >
              {label}
            </text>
          </g>
        );
      })}
    </svg>
  );
}

function RawMediaMtxStream({
  cameraId,
  enabled,
  className,
  overlayIntervalMs = 180,
  onLoadedMetadata,
}: {
  cameraId: string;
  enabled: boolean;
  className?: string;
  overlayIntervalMs?: number;
  onLoadedMetadata?: React.ReactEventHandler<HTMLVideoElement>;
}) {
  const createViewerId = () => {
    const uuid = globalThis.crypto?.randomUUID?.();
    if (uuid) return `web-${uuid.replaceAll("-", "")}`;

    // LAN-hosted HTTP pages are not secure contexts, so randomUUID() may be
    // unavailable even though WebRTC itself is supported by the browser.
    const random = Math.random().toString(36).slice(2);
    return `web-${Date.now().toString(36)}${random}`;
  };
  const videoRef = useRef<HTMLVideoElement | null>(null);
  const pcRef = useRef<RTCPeerConnection | null>(null);
  const [running, setRunning] = useState(false);
  const [error, setError] = useState("");
  const pageVisible = usePageVisible();
  const active = enabled && pageVisible;
  const overlay = useLiveOverlay(cameraId, active, overlayIntervalMs);

  useEffect(() => {
    let disposed = false;
    let connecting = false;
    let reconnecting = false;
    let reconnectTimer: number | undefined;
    let healthTimer: number | undefined;
    let reconnectAttempt = 0;
    const reconnectDelays = [2000, 5000, 10000, 30000];
    type ActiveSession = {
      pc: RTCPeerConnection;
      viewerId: string;
      stream?: MediaStream;
      lastProgressAt: number;
      lastFramesDecoded?: number;
      lastVideoTime?: number;
      highJitterSince?: number;
      closed?: boolean;
    };
    let activeSession: ActiveSession | undefined;

    const waitForIce = async (current: RTCPeerConnection) => {
      if (current.iceGatheringState === "complete") return;
      await new Promise<void>((resolve) => {
        const done = () => {
          if (current.iceGatheringState === "complete") {
            current.removeEventListener("icegatheringstatechange", done);
            resolve();
          }
        };
        current.addEventListener("icegatheringstatechange", done);
        window.setTimeout(() => {
          current.removeEventListener("icegatheringstatechange", done);
          resolve();
        }, 1500);
      });
    };

    const closeSession = (session: ActiveSession | undefined) => {
      if (!session || session.closed) return;
      session.closed = true;
      if (activeSession === session) activeSession = undefined;
      if (pcRef.current === session.pc) pcRef.current = null;
      const video = videoRef.current;
      if (video && video.srcObject === session.stream) video.srcObject = null;
      session.pc.ontrack = null;
      session.pc.onconnectionstatechange = null;
      session.pc.oniceconnectionstatechange = null;
      session.pc.close();
      void api.whep(cameraId, session.viewerId, "DELETE").catch(() => undefined);
    };

    const scheduleReconnect = () => {
      if (disposed || !active || connecting || reconnecting || reconnectTimer !== undefined) return;
      const delay = reconnectDelays[Math.min(reconnectAttempt, reconnectDelays.length - 1)];
      reconnectAttempt = Math.min(reconnectAttempt + 1, reconnectDelays.length - 1);
      setError(`پخش زنده در حال بازیابی است؛ تلاش بعدی تا ${delay / 1000} ثانیه دیگر.`);
      reconnectTimer = window.setTimeout(() => {
        reconnectTimer = undefined;
        void restart();
      }, delay);
    };

    const restart = async () => {
      if (disposed || !active || reconnecting) return;
      reconnecting = true;
      setRunning(false);
      closeSession(activeSession);
      try {
        await connect();
      } finally {
        reconnecting = false;
        // If the camera is temporarily unavailable, keep retrying this tile
        // without requiring a full page refresh.
        if (!disposed && !activeSession) scheduleReconnect();
      }
    };

    const checkHealth = async () => {
      const session = activeSession;
      const video = videoRef.current;
      if (disposed || !session || session.closed || !video) return;

      const now = Date.now();
      let framesDecoded: number | undefined;
      let averageJitterBufferDelay: number | undefined;
      try {
        const stats = await session.pc.getStats();
        stats.forEach((report) => {
          if (report.type !== "inbound-rtp") return;
          const inbound = report as RTCInboundRtpStreamStats & { mediaType?: string };
          if (inbound.kind !== "video" && inbound.mediaType !== "video") return;
          if (typeof inbound.framesDecoded === "number") framesDecoded = inbound.framesDecoded;
          if (
            typeof inbound.jitterBufferDelay === "number" &&
            typeof inbound.jitterBufferEmittedCount === "number" &&
            inbound.jitterBufferEmittedCount > 0
          ) {
            averageJitterBufferDelay =
              inbound.jitterBufferDelay / inbound.jitterBufferEmittedCount;
          }
        });
      } catch {
        // A closed peer connection is handled by the state listeners below.
      }

      const videoAdvanced =
        typeof session.lastVideoTime === "number" &&
        video.currentTime > session.lastVideoTime + 0.01;
      const framesAdvanced =
        typeof framesDecoded === "number" &&
        (typeof session.lastFramesDecoded !== "number" || framesDecoded > session.lastFramesDecoded);
      session.lastVideoTime = video.currentTime;
      session.lastFramesDecoded = framesDecoded;
      if (videoAdvanced || framesAdvanced) session.lastProgressAt = now;

      if (typeof averageJitterBufferDelay === "number" && averageJitterBufferDelay > 1.5) {
        session.highJitterSince ??= now;
      } else {
        session.highJitterSince = undefined;
      }

      const peerIsBroken =
        session.pc.connectionState === "failed" ||
        session.pc.connectionState === "closed" ||
        session.pc.iceConnectionState === "failed" ||
        session.pc.iceConnectionState === "closed";
      const videoIsStalled = now - session.lastProgressAt > 7000;
      const jitterIsGrowing =
        typeof session.highJitterSince === "number" && now - session.highJitterSince > 4000;
      if (peerIsBroken || videoIsStalled || jitterIsGrowing) scheduleReconnect();
    };

    async function connect() {
      if (disposed || !active || !cameraId || connecting) return;
      connecting = true;
      const session: ActiveSession = {
        pc: new RTCPeerConnection(),
        viewerId: createViewerId(),
        lastProgressAt: Date.now(),
      };
      const connection = session.pc;
      activeSession = session;
      pcRef.current = connection;
      setError("");
      connection.addTransceiver("video", { direction: "recvonly" });
      connection.ontrack = (event) => {
        const video = videoRef.current;
        if (disposed || activeSession !== session || !video || event.track.kind !== "video") return;
        // MediaMTX can deliver a valid video track without populating
        // RTCTrackEvent.streams. Build the stream from the track in that
        // case; otherwise the peer is connected but the video stays black.
        session.stream = event.streams[0] ?? new MediaStream([event.track]);
        video.srcObject = session.stream;
        video.defaultPlaybackRate = 1;
        video.playbackRate = 1;
        setRunning(true);
        void video.play().catch(() => undefined);
      };
      connection.onconnectionstatechange = () => {
        if (connection.connectionState === "failed" || connection.connectionState === "closed")
          scheduleReconnect();
        else if (connection.connectionState === "connected") {
          reconnectAttempt = 0;
          setError("");
        }
      };
      connection.oniceconnectionstatechange = () => {
        if (connection.iceConnectionState === "failed" || connection.iceConnectionState === "closed")
          scheduleReconnect();
      };
      try {
        const offer = await connection.createOffer();
        await connection.setLocalDescription(offer);
        await waitForIce(connection);
        if (disposed || activeSession !== session) return;
        const response = await api.whep(
          cameraId,
          session.viewerId,
          "POST",
          connection.localDescription?.sdp ?? "",
        );
        if (!response.ok)
          throw new Error((await response.text()) || `${response.status} ${response.statusText}`);
        if (disposed || activeSession !== session) return;
        await connection.setRemoteDescription({
          type: "answer",
          sdp: await response.text(),
        });
      } catch (cause) {
        if (!disposed && activeSession === session) {
          setError(cause instanceof Error ? cause.message : "اتصال خام MediaMTX برقرار نشد.");
          setRunning(false);
          closeSession(session);
          scheduleReconnect();
        }
      } finally {
        connecting = false;
        if (!disposed && !activeSession) scheduleReconnect();
      }
    }

    if (active && cameraId) {
      void connect();
      healthTimer = window.setInterval(() => void checkHealth(), 2000);
    }
    return () => {
      disposed = true;
      if (reconnectTimer !== undefined) window.clearTimeout(reconnectTimer);
      if (healthTimer !== undefined) window.clearInterval(healthTimer);
      setRunning(false);
      closeSession(activeSession);
    };
  }, [active, cameraId]);

  return (
    <span className={`media-mtx-stream ${className ?? ""}`}>
      <video
        ref={videoRef}
        autoPlay
        muted
        playsInline
        onLoadedMetadata={onLoadedMetadata}
      />
      <LiveOverlaySvg overlay={overlay} />
      {!running && error && <span className="stream-inline-error">{error}</span>}
    </span>
  );
}

function MediaMtxLivePreview({ camera }: { camera?: CameraStatus }) {
  return (
    <section className="panel live-panel">
      <div className="panel-head compact">
        <div>
          <h3>پخش کم‌تاخیر MediaMTX</h3>
        </div>
      </div>
      <div className="video-frame">
        {camera?.id ? (
          <CompositeWebRtcStream cameraId={camera.id} enabled={Boolean(camera.running)} />
        ) : (
          <div className="video-empty"><Video size={34} /><span>دوربینی انتخاب نشده</span></div>
        )}
        {!camera?.running && camera?.id && (
          <div className="video-overlay"><Pause size={17} /> دوربین متوقف است</div>
        )}
      </div>
    </section>
  );
}

function CompositeWebRtcStream({
  cameraId,
  enabled,
  className,
  onLoadedMetadata,
}: {
  cameraId: string;
  enabled: boolean;
  className?: string;
  onLoadedMetadata?: React.ReactEventHandler<HTMLVideoElement>;
}) {
  const videoRef = useRef<HTMLVideoElement>(null);
  const [error, setError] = useState("");
  const pageVisible = usePageVisible();

  useEffect(() => {
    const mountedVideo = videoRef.current;
    if (!mountedVideo) return;
    const video: HTMLVideoElement = mountedVideo;
    video.dataset.previewCameraId = cameraId;
    video.dataset.previewState = "paused";
    delete video.dataset.previewMetrics;
    setError("");
    if (!enabled || !pageVisible || !cameraId) return;

    type Demand = { maxWidth: number; maxHeight: number };
    type InboundSample = {
      timestamp: number; decoded: number; jitterDelay: number; jitterCount: number;
    };
    type Session = {
      peer: RTCPeerConnection;
      abort: AbortController;
      id?: string;
      stream?: MediaStream;
      closed: boolean;
      viewportUpdates: boolean;
      renewalBusy: boolean;
      renewalQueued: boolean;
      renewalFailures: number;
      renewalAbort?: AbortController;
      heartbeatTimer?: number;
      handshakeTimer?: number;
      disconnectTimer?: number;
      cancelIceWait?: () => void;
      statsBusy: boolean;
      previousInbound?: InboundSample;
    };
    let disposed = false;
    let pageSuspended = false;
    let viewportKnown = typeof IntersectionObserver === "undefined";
    let inViewport = true;
    let demand: Demand | undefined;
    let current: Session | undefined;
    let resizeTimer: number | undefined;
    let retryTimer: number | undefined;
    let metricsTimer: number | undefined;
    let retryAttempt = 0;
    const retryDelays = [2000, 5000, 10000, 30000];
    const canStream = () => !disposed && !pageSuspended && viewportKnown && inViewport && demand !== undefined;
    const isCurrent = (session: Session) => canStream() && current === session && !session.closed;
    const closeRemote = (id: string) => { void api.closeWebRtc(id).catch(() => undefined); };

    const closeSession = (session: Session | undefined) => {
      if (!session) return;
      session.closed = true;
      if (current === session) {
        current = undefined;
        window.clearInterval(metricsTimer);
        metricsTimer = undefined;
      }
      session.cancelIceWait?.();
      session.abort.abort();
      session.renewalAbort?.abort();
      window.clearTimeout(session.heartbeatTimer);
      window.clearTimeout(session.handshakeTimer);
      window.clearTimeout(session.disconnectTimer);
      session.peer.ontrack = null;
      session.peer.onconnectionstatechange = null;
      session.peer.oniceconnectionstatechange = null;
      try { session.peer.close(); } catch { /* Cleanup must still release the server lease. */ }
      session.stream?.getTracks().forEach((track) => { try { track.stop(); } catch { /* Already stopped. */ } });
      if (video.srcObject === session.stream) video.srcObject = null;
      if (session.id) {
        closeRemote(session.id);
        session.id = undefined;
      }
    };

    const scheduleRetry = () => {
      if (!canStream() || current || retryTimer !== undefined) return;
      const delay = retryDelays[Math.min(retryAttempt, retryDelays.length - 1)];
      retryAttempt = Math.min(retryAttempt + 1, retryDelays.length - 1);
      video.dataset.previewState = "retrying";
      retryTimer = window.setTimeout(() => {
        retryTimer = undefined;
        void connect();
      }, delay);
    };

    const fail = (session: Session, message = "پخش زنده در حال بازیابی است.") => {
      if (!isCurrent(session)) return;
      closeSession(session);
      setError(message);
      scheduleRetry();
    };

    const scheduleHeartbeat = (session: Session) => {
      window.clearTimeout(session.heartbeatTimer);
      if (isCurrent(session)) session.heartbeatTimer = window.setTimeout(() => void renew(session), 10000);
    };

    const scheduleResize = () => {
      window.clearTimeout(resizeTimer);
      resizeTimer = window.setTimeout(() => {
        resizeTimer = undefined;
        if (current) void renew(current);
      }, 200);
    };

    async function renew(session: Session) {
      if (!isCurrent(session) || !session.id || !session.viewportUpdates || !demand) return;
      if (session.renewalBusy) { session.renewalQueued = true; return; }
      session.renewalBusy = true;
      session.renewalQueued = false;
      window.clearTimeout(session.heartbeatTimer);
      const sent = { ...demand };
      const abort = new AbortController();
      session.renewalAbort = abort;
      const timeout = window.setTimeout(() => abort.abort(), 8000);
      try {
        await api.updateWebRtc(session.id, sent, abort.signal);
        if (isCurrent(session)) session.renewalFailures = 0;
      } catch (cause) {
        if (isCurrent(session) && ((cause instanceof ApiError && cause.status === 404) || ++session.renewalFailures >= 2))
          fail(session);
      } finally {
        window.clearTimeout(timeout);
        session.renewalAbort = undefined;
        session.renewalBusy = false;
        if (isCurrent(session)) {
          scheduleHeartbeat(session);
          if (session.renewalQueued || demand?.maxWidth !== sent.maxWidth || demand?.maxHeight !== sent.maxHeight)
            scheduleResize();
        }
      }
    }

    const waitForIce = (session: Session) => new Promise<void>((resolve) => {
      if (session.peer.iceGatheringState === "complete" || !isCurrent(session)) { resolve(); return; }
      let timer: number;
      const finish = () => {
        window.clearTimeout(timer);
        session.peer.removeEventListener("icegatheringstatechange", changed);
        session.cancelIceWait = undefined;
        resolve();
      };
      const changed = () => { if (session.peer.iceGatheringState === "complete") finish(); };
      session.cancelIceWait = finish;
      session.peer.addEventListener("icegatheringstatechange", changed);
      timer = window.setTimeout(finish, 1500);
    });

    async function connect() {
      if (!canStream() || current || !demand) return;
      let peer: RTCPeerConnection;
      try { peer = new RTCPeerConnection(); }
      catch {
        setError("پخش زنده در این مرورگر برقرار نشد.");
        scheduleRetry();
        return;
      }
      const session: Session = {
        peer, abort: new AbortController(), closed: false, viewportUpdates: false,
        renewalBusy: false, renewalQueued: false, renewalFailures: 0, statsBusy: false,
      };
      current = session;
      video.dataset.previewState = "connecting";
      delete video.dataset.previewMetrics;
      session.handshakeTimer = window.setTimeout(() => fail(session), 30000);
      const connectionChanged = () => {
        if (!isCurrent(session)) return;
        if (session.peer.connectionState === "connected") {
          window.clearTimeout(session.handshakeTimer);
          window.clearTimeout(session.disconnectTimer);
          session.disconnectTimer = undefined;
          retryAttempt = 0;
          setError("");
          video.dataset.previewState = "connected";
        } else if (session.peer.connectionState === "failed" || session.peer.connectionState === "closed" ||
                   session.peer.iceConnectionState === "failed" || session.peer.iceConnectionState === "closed") {
          fail(session);
        } else if (session.peer.connectionState === "disconnected" && session.disconnectTimer === undefined) {
          session.disconnectTimer = window.setTimeout(() => {
            if (session.peer.connectionState !== "connected") fail(session);
          }, 4000);
        }
      };
      session.peer.onconnectionstatechange = connectionChanged;
      session.peer.oniceconnectionstatechange = connectionChanged;
      session.peer.ontrack = (event) => {
        if (!isCurrent(session) || event.track.kind !== "video") return;
        session.stream = event.streams[0] ?? new MediaStream([event.track]);
        video.srcObject = session.stream;
        void video.play().catch(() => undefined);
      };
      try {
        session.peer.addTransceiver("video", { direction: "recvonly" });
        const offer = await session.peer.createOffer();
        if (!isCurrent(session)) return;
        await session.peer.setLocalDescription(offer);
        if (!isCurrent(session)) return;
        await waitForIce(session);
        if (!isCurrent(session)) return;
        const answer = await api.webRtcOffer(cameraId, {
          type: "offer",
          sdp: session.peer.localDescription?.sdp ?? "",
          ...demand,
        }, session.abort.signal);
        if (!isCurrent(session)) { closeRemote(answer.sessionId); return; }
        // Retain the ID before applying SDP so any negotiation failure closes it.
        session.id = answer.sessionId;
        session.viewportUpdates = answer.supportsViewportUpdates === true;
        await session.peer.setRemoteDescription({
          type: answer.type as RTCSdpType,
          sdp: answer.sdp,
        });
        if (!isCurrent(session)) { closeSession(session); return; }
        metricsTimer = window.setInterval(() => void collectMetrics(), 2000);
        if (session.viewportUpdates) void renew(session);
      } catch (cause) {
        if (isCurrent(session)) fail(session, cause instanceof Error ? cause.message : "پخش زنده برقرار نشد.");
      }
    }

    const reconcile = () => {
      if (canStream()) {
        if (!current && retryTimer === undefined) void connect();
        return;
      }
      window.clearTimeout(retryTimer);
      window.clearTimeout(resizeTimer);
      retryTimer = resizeTimer = undefined;
      closeSession(current);
      video.dataset.previewState = "paused";
      delete video.dataset.previewMetrics;
      setError("");
    };

    const measure = () => {
      const bounds = video.getBoundingClientRect();
      const next = bounds.width >= 2 && bounds.height >= 2
        ? { maxWidth: Math.ceil(bounds.width), maxHeight: Math.ceil(bounds.height) } : undefined;
      const changed = next?.maxWidth !== demand?.maxWidth || next?.maxHeight !== demand?.maxHeight;
      demand = next;
      video.dataset.previewDemandWidth = String(next?.maxWidth ?? 0);
      video.dataset.previewDemandHeight = String(next?.maxHeight ?? 0);
      reconcile();
      if (changed && current?.id) scheduleResize();
    };
    const resizeObserver = typeof ResizeObserver !== "undefined" ? new ResizeObserver(measure) : undefined;
    resizeObserver?.observe(video);
    const intersectionObserver = typeof IntersectionObserver !== "undefined"
      ? new IntersectionObserver((entries) => {
          viewportKnown = true;
          inViewport = entries.some((entry) => entry.isIntersecting);
          reconcile();
        }) : undefined;
    intersectionObserver?.observe(video);
    const suspend = () => { pageSuspended = true; reconcile(); };
    const resume = () => { pageSuspended = false; measure(); };
    window.addEventListener("resize", measure);
    window.addEventListener("pagehide", suspend);
    window.addEventListener("pageshow", resume);

    // Keep one latest diagnostic sample per visible video. No per-frame React
    // state, server posts, source URLs or unbounded measurement history.
    const collectMetrics = async () => {
      const session = current;
      if (!session || !isCurrent(session) || session.statsBusy) return;
      session.statsBusy = true;
      try {
        const reports = await session.peer.getStats();
        if (!isCurrent(session)) return;
        reports.forEach((report) => {
          const inbound = report as RTCInboundRtpStreamStats & {
            mediaType?: string; freezeCount?: number;
          };
          if (report.type !== "inbound-rtp" || (inbound.kind !== "video" && inbound.mediaType !== "video") ||
              typeof inbound.framesDecoded !== "number") return;
          const sample: InboundSample = {
            timestamp: inbound.timestamp, decoded: inbound.framesDecoded ?? 0,
            jitterDelay: inbound.jitterBufferDelay ?? 0, jitterCount: inbound.jitterBufferEmittedCount ?? 0,
          };
          const previous = session.previousInbound;
          session.previousInbound = sample;
          const elapsed = previous ? sample.timestamp - previous.timestamp : 0;
          const emitted = previous ? sample.jitterCount - previous.jitterCount : 0;
          const quality = video.getVideoPlaybackQuality?.();
          video.dataset.previewMetrics = JSON.stringify({
            timestampMs: Math.round(performance.now()),
            decodedFps: elapsed > 0 ? Math.max(0, (sample.decoded - previous!.decoded) * 1000 / elapsed) : 0,
            jitterMs: emitted > 0 ? Math.max(0, (sample.jitterDelay - previous!.jitterDelay) * 1000 / emitted) : 0,
            framesDropped: inbound.framesDropped ?? 0,
            videoDroppedFrames: quality?.droppedVideoFrames ?? 0,
            freezeCount: inbound.freezeCount,
            width: video.videoWidth, height: video.videoHeight,
          });
        });
      } catch { /* The lifecycle handler recovers closed connections. */ }
      finally { session.statsBusy = false; }
    };
    measure();
    return () => {
      disposed = true;
      resizeObserver?.disconnect();
      intersectionObserver?.disconnect();
      window.removeEventListener("resize", measure);
      window.removeEventListener("pagehide", suspend);
      window.removeEventListener("pageshow", resume);
      window.clearTimeout(resizeTimer);
      window.clearTimeout(retryTimer);
      window.clearInterval(metricsTimer);
      closeSession(current);
      video.dataset.previewState = "paused";
      delete video.dataset.previewMetrics;
    };
  }, [cameraId, enabled, pageVisible]);

  return (
    <>
      <video
        ref={videoRef}
        className={className}
        autoPlay
        muted
        playsInline
        onLoadedMetadata={onLoadedMetadata}
      />
      {error && <span className="stream-inline-error">{error}</span>}
    </>
  );
}

function RoiCanvas({
  cameraId,
  roi,
  className,
  live = false,
  enabled = true,
  editable = true,
  onChange,
}: {
  cameraId: string;
  roi?: NamedRoi;
  className?: string;
  live?: boolean;
  enabled?: boolean;
  editable?: boolean;
  onChange: (points: { x: number; y: number }[]) => void;
}) {
  const confirmDelete = useConfirmDelete();
  const ref = useRef<HTMLDivElement>(null);
  const stageRef = useRef<HTMLDivElement>(null);
  const refreshTimer = useRef<number>();
  const [stamp, setStamp] = useState(Date.now());
  const [imageSize, setImageSize] = useState({ width: 16, height: 9 });
  const [imageSource, setImageSource] = useState(() =>
    api.snapshotUrl(cameraId),
  );
  useEffect(() => {
    if (refreshTimer.current) window.clearTimeout(refreshTimer.current);
    if (!enabled) {
      setImageSource("");
      return () => undefined;
    }
    setImageSource(api.snapshotUrl(cameraId));
    return () => {
      if (refreshTimer.current) window.clearTimeout(refreshTimer.current);
    };
  }, [cameraId, stamp, enabled]);
  const scheduleRefresh = () => {
    if (refreshTimer.current) window.clearTimeout(refreshTimer.current);
    refreshTimer.current = window.setTimeout(() => setStamp(Date.now()), 250);
  };
  const edit = (event: React.MouseEvent) => {
    if (!editable || !roi || !stageRef.current) return;
    const rect = stageRef.current.getBoundingClientRect();
    const x = Math.max(
      0,
      Math.min(1, (event.clientX - rect.left) / rect.width),
    );
    const y = Math.max(
      0,
      Math.min(1, (event.clientY - rect.top) / rect.height),
    );
    onChange([...roi.points, { x, y }]);
  };
  const undo = () => roi && onChange(roi.points.slice(0, -1));
  return (
    <div className={`roi-canvas-wrap ${className ?? ""}`}>
      <div className={`roi-canvas ${editable ? "is-editable" : "is-readonly"}`} ref={ref} onClick={edit}>
        <div
          ref={stageRef}
          className="roi-image-stage"
          style={{ aspectRatio: `${imageSize.width} / ${imageSize.height}` }}
        >
          {!enabled ? (
            <div className="video-empty"><Pause size={22} /><span>دوربین غیرفعال است</span></div>
          ) : live ? (
            <CompositeWebRtcStream
              cameraId={cameraId}
              enabled
              onLoadedMetadata={(event) =>
                setImageSize({
                  width: event.currentTarget.videoWidth || 16,
                  height: event.currentTarget.videoHeight || 9,
                })
              }
            />
          ) : (
            <img
              src={imageSource}
              alt="آخرین تصویر دوربین"
              onLoad={(event) => {
                setImageSize({
                  width: event.currentTarget.naturalWidth || 16,
                  height: event.currentTarget.naturalHeight || 9,
                });
                scheduleRefresh();
              }}
              onError={scheduleRefresh}
            />
          )}
          <svg viewBox="0 0 1 1" preserveAspectRatio="none">
            <polygon
              points={(roi?.points ?? []).map((p) => `${p.x},${p.y}`).join(" ")}
              fill="rgba(61,143,247,.15)"
              stroke="#62b0ff"
              strokeWidth=".006"
            />
            {(roi?.points ?? []).map((p, index) => (
              <circle
                key={index}
                cx={p.x}
                cy={p.y}
                r=".012"
                fill="#fff"
                stroke="#318af0"
                strokeWidth=".004"
              />
            ))}
          </svg>
        </div>
        {!roi && (
          <div className="video-empty">
            <Camera size={32} />
            <span>یک ROI انتخاب یا ایجاد کنید</span>
          </div>
        )}
      </div>
      <div className="canvas-actions">
        <button
          className="icon-button"
          onClick={(e) => {
            e.stopPropagation();
            setStamp(Date.now());
          }}
          title="تازه‌سازی"
        >
          <RefreshCw size={15} />
        </button>
        <ActionBar active={editable}><Button variant="soft" icon={Move}
          onClick={async () => { if (await confirmDelete("آخرین نقطهٔ ROI حذف شود؟")) undo(); }}
          disabled={!roi?.points.length}>حذف آخرین نقطه</Button></ActionBar>

      </div>
    </div>
  );
}
function CameraProperties({ draft, update, active }: {
  draft: CameraSettings;
  update: (key: string, value: unknown) => void;
  active: boolean;
}) {
  return (
    <section className="panel">
      <div className="form-grid">
        <CameraPropertyFields name={draft.name} cameraCode={draft.cameraCode ?? ""}
          enabled={draft.enabled !== false} reconnectDelaySec={draft.reconnectDelaySec}
          onName={value => update("name", value)} onCameraCode={value => update("cameraCode", value)}
          onEnabled={value => update("enabled", value)} onReconnectDelay={value => update("reconnectDelaySec", value)} />
        <CameraSourceFields active={active} cameraId={draft.id} sourceUrl={draft.sourceUrl} transport={draft.transport}
          onSource={value => update("sourceUrl", value)} onTransport={value => update("transport", value)} />
      </div>
    </section>
  );
}

function CameraProcessingOptions({
  draft,
  update,
  profile,
  models,
}: {
  draft: CameraSettings;
  update: (key: string, value: unknown) => void;
  profile: (name: "weak" | "balanced" | "high") => void;
  models: ModelInfo[];
}) {
  const definitions = draft.recognitionDefinitions ?? [];
  const plateDefinitions = definitions.filter(definition => definition.kind === "Plate");
  return (
    <div className="settings-grid">
      <section className="panel">
        <div className="panel-head"><h3>نمایش تشخیص‌ها</h3></div>
        <div className="form-grid">
          <label className="check-field">
            <input
              type="checkbox"
              checked={draft.drawBoxes}
              onChange={(e) => update("drawBoxes", e.target.checked)}
            />
            <span>نمایش Drawing، ROI و کادر تشخیص</span>
          </label>
          <Field label="مدت نمایش کادر تشخیص (ms)" >
            <input
              type="number"
              min="0"
              max="60000"
              step="100"
              value={draft.detectionOverlayHoldMs}
              onChange={(e) => update("detectionOverlayHoldMs", Number(e.target.value))}
            />
          </Field>
        </div>
      </section>
      {plateDefinitions.length > 0 && <section className="panel">
        <div className="panel-head"><h3>Supplementary OCR for queued plates</h3></div>
        <div className="form-grid">
          {plateDefinitions.map(definition => <label key={definition.id} className="check-field">
            <input type="checkbox" checked={definition.supplementaryOcr ?? true} onChange={(event) =>
              update("recognitionDefinitions", definitions.map(item => item.id === definition.id
                ? { ...item, supplementaryOcr: event.target.checked, revision: item.revision + 1 }
                : item))} />
            <span>{definition.name}</span>
          </label>)}
        </div>
      </section>}
      <section className="panel">
        <div className="panel-head">
          <div>
            <h3>Motion Gate و نرخ‌ها</h3>
          </div>
          <Toggle
            checked={draft.motionGateEnabled}
            onChange={(value) => update("motionGateEnabled", value)}
          />
        </div>
        <div className="form-grid">
          <Field label="Motion FPS">
            <input
              type="number"
              min="1"
              value={draft.motionFps}
              onChange={(e) => update("motionFps", Number(e.target.value))}
            />
          </Field>
          <Field label="Motion threshold">
            <input
              type="number"
              value={draft.motionThreshold}
              onChange={(e) =>
                update("motionThreshold", Number(e.target.value))
              }
            />
          </Field>
          <Field label="Changed percent">
            <input
              type="number"
              step=".01"
              value={draft.motionChangedPercent}
              onChange={(e) =>
                update("motionChangedPercent", Number(e.target.value))
              }
            />
          </Field>
          <Field label="ROI scale %">
            <input
              type="number"
              min="25"
              max="300"
              value={draft.motionRoiScalePercent}
              onChange={(e) =>
                update("motionRoiScalePercent", Number(e.target.value))
              }
            />
          </Field>
          <Field label="Motion hold (ms)">
            <input
              type="number"
              min="0"
              value={draft.motionHoldMs}
              onChange={(e) => update("motionHoldMs", Number(e.target.value))}
            />
          </Field>
          <Field label="Active detection FPS">
            <input
              type="number"
              min="0"
              value={draft.activeDetectionFps}
              onChange={(e) =>
                update("activeDetectionFps", Number(e.target.value))
              }
            />
          </Field>
          <Field label="Idle detection FPS" hint="0 یعنی توقف inference">
            <input
              type="number"
              min="0"
              value={draft.idleDetectionFps}
              onChange={(e) =>
                update("idleDetectionFps", Number(e.target.value))
              }
            />
          </Field>
        </div>
      </section>
      <section className="panel profile-panel">
        <div className="panel-head">
          <div>
            <h3>Performance profiles</h3>
          </div>
          <Gauge size={18} />
        </div>
        <div className="profile-grid">
          <button onClick={() => profile("weak")}>
            <b>Weak / virtual 6-core</b>
            <span>INT8 · ۵ FPS · یک thread</span>
          </button>
          <button className="recommended" onClick={() => profile("balanced")}>
            <b>Balanced / normal system</b>
            <span>پیشنهادی · ۸ FPS · دو thread</span>
          </button>
          <button onClick={() => profile("high")}>
            <b>High / realtime</b>
            <span>۱۵ FPS · چهار thread</span>
          </button>
        </div>
        <div className="model-list">
          <b>مدل‌های قابل انتخاب سرویس</b>
          {models.slice(0, 8).map((model) => (
            <span key={model.relativePath}>
              {model.module} · {model.name}
            </span>
          ))}
          {!models.length && (
            <small>
              فهرست مدل در حال حاضر خالی است یا endpoint در دسترس نیست.
            </small>
          )}
        </div>
      </section>
    </div>
  );
}
function ProcessingSettings({
  draft,
  roi,
  setActiveRoi,
  updateRoi,
  update,
  models,
  addTask,
  addRoi,
  removeRoi,
}: {
  draft: CameraSettings;
  roi?: NamedRoi;
  setActiveRoi: (id: string) => void;
  updateRoi: (roi: NamedRoi) => void;
  update: (key: string, value: unknown) => void;
  models: ModelInfo[];
  addTask: (type?: string) => void;
  addRoi: () => void;
  removeRoi: () => void;
}) {
  return (
    <section className="panel processing-panel">
      <div className="panel-head">
        <div>
          <h3>Processing tree</h3>
        </div>
        <ActionBar>
          <Button
            variant="soft"
            icon={Plus}
            onClick={() => addTask("Plate")}
            disabled={!roi}
          >
            Plate
          </Button>
          <Button
            variant="soft"
            icon={Plus}
            onClick={() => addTask("Face")}
            disabled={!roi}
          >
            Face
          </Button>
          <Button
            variant="soft"
            icon={Plus}
            onClick={() => addTask("Palm")}
            disabled={!roi}
          >
            Palm
          </Button>
        </ActionBar>
      </div>
      <div className="processing-body">
        <aside className="roi-tree">
          <ActionBar>
            <Button variant="soft" icon={Plus} onClick={addRoi}>
              ROI جدید
            </Button>
            <Button
              variant="danger"
              icon={Trash2}
              disabled={!roi}
              onClick={removeRoi}
            >
              حذف ROI
            </Button>
          </ActionBar>
          {draft.rois.map((item) => (
            <button
              key={item.id}
              className={roi?.id === item.id ? "active" : ""}
              onClick={() => setActiveRoi(item.id)}
            >
              <div>
                <b>{item.name}</b>
                <span>
                  {item.processing.length} task ·{" "}
                  {item.processingMode === "Parallel" ? "همزمان" : "سریالی"} ·{" "}
                  {item.enabled ? "فعال" : "غیرفعال"}
                </span>
              </div>
              <i
                className={`status-dot ${item.enabled ? "online" : "muted"}`}
              />
            </button>
          ))}
          {!draft.rois.length && (
            <Empty
              icon={Radio}
              title="ROI ندارید"
              text="در تب preview یک ROI بسازید."
            />
          )}
        </aside>
        <div className="task-editor"><RecordActionScope key={roi?.id}>
          {roi ? (
            <>
              <div className="roi-editor-head">
                <Field label="نام ROI">
                  <input
                    value={roi.name}
                    onChange={(e) =>
                      updateRoi({ ...roi, name: e.target.value })
                    }
                  />
                </Field>
                <Field label="اجرای پردازش‌های این ROI">
                  <select
                    value={roi.processingMode}
                    onChange={(e) =>
                      updateRoi({
                        ...roi,
                        processingMode: e.target.value as NamedRoi["processingMode"],
                      })
                    }
                  >
                    <option value="Sequential">سریالی (زنجیره‌ای)</option>
                    <option value="Parallel">همزمان (موازی)</option>
                  </select>
                </Field>
                <label className="check-field">
                  <input
                    type="checkbox"
                    checked={roi.enabled}
                    onChange={(e) =>
                      updateRoi({ ...roi, enabled: e.target.checked })
                    }
                  />
                  <span>ROI فعال</span>
                </label>
              </div>
              {roi.processing.map((task) => (
                <TaskEditor
                  key={task.id}
                  task={task}
                  onChange={(next) =>
                    updateRoi({
                      ...roi,
                      processing: roi.processing.map((item) =>
                        item.id === task.id ? next : item,
                      ),
                    })
                  }
                  onDelete={() =>
                    updateRoi({
                      ...roi,
                      processing: roi.processing.filter(
                        (item) => item.id !== task.id,
                      ),
                    })
                  }
                  models={models}
                />
              ))}
              {!roi.processing.length && (
                <Empty
                  icon={SlidersHorizontal}
                  title="پردازشی برای این ROI نیست"
                  text="Plate، Face یا Palm را اضافه کنید."
                />
              )}
            </>
          ) : (
            <Empty
              icon={Radio}
              title="ROI را انتخاب کنید"
            />
          )}
        </RecordActionScope></div>
      </div>
    </section>
  );
}

type ModelCapability = "plate" | "plateRecognition" | "faceDetection" | "faceRecognition" | "palmDetection" | "palmRecognition" | "vehicleColor" | "vehicleDetection";

function isModelForCapability(model: ModelInfo, capability: ModelCapability) {
  const advertised = model.capability?.toLowerCase();
  const expected = capability.toLowerCase();
  const text = `${model.module} ${model.name} ${model.relativePath}`.toLowerCase();

  // Palm/Face must also pass a name/path guard. Older service builds exposed
  // shared Models/* files under every module with a misleading capability.
  if (capability === "palmRecognition") {
    const isPalm = text.includes("ccnet") || text.includes("ppnet") || text.includes("palm");
    return isPalm && (!advertised || advertised === expected);
  }
  if (capability === "palmDetection") {
    const isPalm = text.includes("palm") || text.includes("hand");
    return isPalm && !text.includes("ccnet") && !text.includes("ppnet") && (!advertised || advertised === expected);
  }
  if (capability === "faceRecognition") {
    const isFace = text.includes("face") && text.includes("sface");
    return isFace && (!advertised || advertised === expected);
  }
  if (capability === "faceDetection") {
    const isFace = text.includes("face") && text.includes("yunet");
    return isFace && (!advertised || advertised === expected);
  }
  if (advertised) return advertised === expected;
  if (capability === "plate") return text.includes("plate");
  return text.includes("ocr") || text.includes("char");
}

function ModelSelect({
  label,
  value,
  onChange,
  models,
  capability,
  wide,
}: {
  label: string;
  value: string;
  onChange: (value: string) => void;
  models: ModelInfo[];
  capability: ModelCapability;
  wide?: boolean;
}) {
  const modelValue = (model: ModelInfo) => model.name || model.relativePath;
  const modelText = (model: ModelInfo) => model.name || model.relativePath;
  const familyModels = models.filter((model) => isModelForCapability(model, capability));
  // Never fall back to the complete catalog: a detector/recognizer combo must
  // remain scoped to its own modality even when the service returns no match.
  const available = familyModels;
  const currentModel = available.find(
    (model) => model.name === value || model.relativePath === value,
  );
  const options = available.some(
    (model) => model.name === value || model.relativePath === value,
  )
    ? available
    : value
      ? [
          {
            name: value,
            relativePath: value,
            module: "Current",
            packaged: false,
          },
          ...available,
        ]
      : available;
  const selectedValue = currentModel ? modelValue(currentModel) : value;
  return (
    <Field label={label} wide={wide}>
      <select
        dir="ltr"
        value={selectedValue}
        onChange={(e) => onChange(e.target.value)}
      >
        {!options.length && (
          <option value={value}>{value || "مدلی از سرویس گزارش نشده"}</option>
        )}
        {options.map((model) => (
          <option key={`${model.module}:${model.relativePath}:${model.name}`} value={modelValue(model)}>
            {modelText(model)}
          </option>
        ))}
      </select>
    </Field>
  );
}

function modelFamilyModels(
  models: ModelInfo[],
  capability: ModelCapability,
) {
  return models.filter((model) => isModelForCapability(model, capability));
}

function InputSizeSelect({
  task,
  models,
  capability,
  fallback,
  onChange,
}: {
  task: ProcessingTask;
  models: ModelInfo[];
  capability: "plate" | "faceDetection" | "palmDetection";
  fallback: number;
  onChange: (value: number) => void;
}) {
  const value = n(option(task, "inputSize", fallback), fallback);
  const modelValue = s(option(task, "modelFile", ""));
  const selected = modelFamilyModels(models, capability).find(
    (model) => model.name === modelValue || model.relativePath === modelValue,
  );
  const declaredSizes = (selected?.inputSizes ?? []).filter(
    (size): size is number => Number.isInteger(size) && size > 0,
  );
  const sizes = declaredSizes.length ? declaredSizes : [value];
  const options = sizes.includes(value) ? sizes : [value, ...sizes];

  return (
    <Field label="Input size">
      <select
        dir="ltr"
        value={String(value)}
        onChange={(e) => onChange(Number(e.target.value))}
      >
        {options.sort((a, b) => a - b).map((size) => (
          <option key={size} value={size}>
            {size}
          </option>
        ))}
      </select>
    </Field>
  );
}

function TaskEditor({
  task,
  onChange,
  onDelete,
  models,
}: {
  task: ProcessingTask;
  onChange: (next: ProcessingTask) => void;
  onDelete: () => void;
  models: ModelInfo[];
}) {
  const confirmDelete = useConfirmDelete();
  const face = task.type.toLocaleLowerCase() === "face";
  const palm = task.type.toLocaleLowerCase() === "palm";
  const [sectionTab, setSectionTab] = useState<"detection" | "recognition" | "tracking" | "color">("detection");
  const color = { enabled: true, modelFile: "vehicle-attributes-recognition-barrier-0039.onnx",
    vehicleDetectorModelFile: "yolox_nano.onnx", vehicleDetectionConfidence: .30, vehicleNmsIoU: .45,
    maxFps: 2, trackTimeoutMs: 3000, medianFilterEnabled: true, drawSampleRegion: true, ...task.vehicleColor };
  const setColor = (key: keyof typeof color, value: string | number | boolean) =>
    onChange({ ...task, vehicleColor: { ...color, [key]: value } });
  const selectedColorModel = models.find(model => isModelForCapability(model, "vehicleColor") &&
    (model.name === color.modelFile || model.relativePath === color.modelFile));
  const [cardExpanded, setCardExpanded] = useState(false);
  useEffect(() => {
    setSectionTab("detection");
    setCardExpanded(false);
  }, [task.id, task.type]);
  const set = (key: string, value: unknown) =>
    onChange(setOption(task, key, value));
  const setModel = (value: string, capability: "plate" | "plateRecognition" | "faceDetection" | "palmDetection" | "palmRecognition") => {
    // Detection and OCR are two independent stages. The OCR combo must only
    // update CharacterModelFile; changing it must never replace the plate
    // detector selected in ModelFile.
    const optionKey = capability === "plateRecognition" ? "characterModelFile" : capability === "palmRecognition" ? "recognitionModelFile" : capability === "palmDetection" ? "detectorModelFile" : "modelFile";
    let next = setOption(task, optionKey, value);
    const selected = modelFamilyModels(models, capability).find(
      (model) => model.name === value || model.relativePath === value,
    );
    const declaredSize = selected?.inputSizes?.find(
      (size) => Number.isInteger(size) && size > 0,
    );
    if (capability !== "plateRecognition" && declaredSize)
      next = setOption(next, capability === "palmDetection" ? "detectorInputSize" : "inputSize", declaredSize);
    onChange(next);
  };
  return (
    <div className="task-card detailed selectable-record">
      <div className="task-card-top">
        <button
          type="button"
          className="task-card-toggle"
          onClick={() => setCardExpanded((expanded) => !expanded)}
          aria-expanded={cardExpanded}
        >
          <div className="task-symbol">
            {face ? <UserRound size={17} /> : palm ? <Hand size={17} /> : <Radio size={17} />}
          </div>
          <div className="task-card-summary">
            <b>{task.name}</b>
            <span>{task.type}</span>
          </div>
          <ChevronDown size={16} className={cardExpanded ? "expanded" : ""} />
        </button>
        <Toggle
          checked={task.enabled}
          onChange={(value) => onChange({ ...task, enabled: value })}
        />
        <RecordActions id={task.id} label={task.name}>
          <Button variant="danger" icon={Trash2} onClick={async () => { if (await confirmDelete(`پردازش «${task.name}» حذف شود؟`)) onDelete(); }}>حذف پردازش</Button>
        </RecordActions>
      </div>
      {cardExpanded && <>
      <div className="task-name-field">
        <Field label="نام task">
          <input
            value={task.name}
            onChange={(e) => onChange({ ...task, name: e.target.value })}
          />
        </Field>
      </div>
      <div className="tab-bar process-tabs" role="tablist" aria-label="بخش‌های پردازش">
        <button
          className={sectionTab === "detection" ? "active" : ""}
          onClick={() => setSectionTab("detection")}
          role="tab"
          aria-selected={sectionTab === "detection"}
        >
          {face ? "تشخیص چهره" : palm ? "تشخیص کف دست" : "تشخیص پلاک"}
        </button>
        <button
          className={sectionTab === "recognition" ? "active" : ""}
          onClick={() => setSectionTab("recognition")}
          role="tab"
          aria-selected={sectionTab === "recognition"}
        >
          {face ? "شناسایی چهره" : palm ? "شناسایی کف دست" : "خواندن پلاک"}
        </button>
        <button
          className={sectionTab === "tracking" ? "active" : ""}
          onClick={() => setSectionTab("tracking")}
          role="tab"
          aria-selected={sectionTab === "tracking"}
        >
          ردیابی و سابقه
        </button>
        {!face && !palm && <button className={sectionTab === "color" ? "active" : ""}
          onClick={() => setSectionTab("color")} role="tab" aria-selected={sectionTab === "color"}>رنگ خودرو</button>}
      </div>
      {!face && !palm && (
        <>
        {sectionTab === "color" && <div className="processing-option-section plate-section">
          <div className="processing-section-head">
            <div><b>رنگ خودرو</b></div>
            <Toggle checked={color.enabled} onChange={value => setColor("enabled", value)} />
          </div>
          <div className="task-fields">
            <ModelSelect label="مدل رنگ" value={color.modelFile} onChange={value => setColor("modelFile", value)} models={models} capability="vehicleColor" wide />
            {selectedColorModel?.colorContract && <div className="field wide" dir="ltr">
              {selectedColorModel.inputWidth} × {selectedColorModel.inputHeight} · {selectedColorModel.colorContract.colorOrder}
              {" · "}{selectedColorModel.colorContract.labels.join(", ")}
            </div>}
            <ModelSelect label="مدل تشخیص خودرو" value={color.vehicleDetectorModelFile} onChange={value => setColor("vehicleDetectorModelFile", value)} models={models} capability="vehicleDetection" wide />
            <Field label="حداقل اطمینان کادر خودرو"><input type="number" min=".01" max="1" step=".01" value={color.vehicleDetectionConfidence} onChange={e => setColor("vehicleDetectionConfidence", Number(e.target.value))} /></Field>
            <Field label="Vehicle NMS IoU"><input type="number" min=".01" max="1" step=".01" value={color.vehicleNmsIoU} onChange={e => setColor("vehicleNmsIoU", Number(e.target.value))} /></Field>
            <Field label="حداکثر نرخ تحلیل رنگ (FPS)"><input type="number" min="1" max="10" value={color.maxFps} onChange={e => setColor("maxFps", Number(e.target.value))} /></Field>
            <Field label="مهلت ردیابی رنگ (ms)"><input type="number" min="1" max="60000" value={color.trackTimeoutMs} onChange={e => setColor("trackTimeoutMs", Number(e.target.value))} /></Field>
            <Field label="کاهش نویز تصویر رنگ (Median 3×3)"><Toggle checked={color.medianFilterEnabled} onChange={value => setColor("medianFilterEnabled", value)} /></Field>
            <Field label="نمایش کادر خودرو"><Toggle checked={color.drawSampleRegion} onChange={value => setColor("drawSampleRegion", value)} /></Field>
          </div>
        </div>}
        {sectionTab === "detection" && <div className="processing-option-section plate-section">
          <div className="processing-section-head">
            <div>
              <b>۱. تشخیص پلاک</b>
            </div>
            <Toggle
              checked={task.enabled}
              onChange={(value) => onChange({ ...task, enabled: value })}
            />
          </div>
          <div className="task-fields">
            <ModelSelect
              label="Model"
              value={s(option(task, "modelFile", "best.hshmodel"))}
              onChange={(value) => setModel(value, "plate")}
              models={models}
              capability="plate"
              wide
            />
            <InputSizeSelect
              task={task}
              models={models}
              capability="plate"
              fallback={416}
              onChange={(value) => set("inputSize", value)}
            />
            <Field label="Preprocessing">
              <select
                value={s(option(task, "preprocessing", "Standard"))}
                onChange={(e) => set("preprocessing", e.target.value)}
              >
                <option>None</option>
                <option>Standard</option>
                <option>Advanced</option>
              </select>
            </Field>
            <Field label="Plate box confidence">
              <input
                type="number"
                min="0"
                max="1"
                step=".01"
                value={n(option(task, "confidence", 0.35))}
                onChange={(e) => set("confidence", Number(e.target.value))}
              />
            </Field>
            <Field label="Character / OCR confidence">
              <input type="number" min="0" max="1" step=".01"
                value={n(option(task, "characterConfidence", 0.35))}
                onChange={(e) => set("characterConfidence", Number(e.target.value))} />
            </Field>
            <Field label="NMS IoU">
              <input
                type="number"
                min="0"
                max="1"
                step=".01"
                value={n(option(task, "nmsIoU", 0.45))}
                onChange={(e) => set("nmsIoU", Number(e.target.value))}
              />
            </Field>
          </div>
        </div>}
        {sectionTab === "recognition" && <div className="processing-option-section plate-section">
          <div className="processing-section-head">
            <div>
              <b>۲. خواندن کاراکترهای پلاک</b>
            </div>
            <Toggle
              checked={Boolean(option(task, "characterRecognitionEnabled", false))}
              onChange={(value) => set("characterRecognitionEnabled", value)}
            />
          </div>
          <div className="task-fields">
            <ModelSelect
              label="Recognition model"
              value={s(option(task, "characterModelFile", "ocr_crnn.onnx"))}
              onChange={(value) => setModel(value, "plateRecognition")}
              models={models}
              capability="plateRecognition"
              wide
            />
            {task.executionMode !== "TrackAndQueue" && <label className="check-field">
              <input type="checkbox" checked={option(task, "supplementaryOcr", true) !== false}
                onChange={(event) => set("supplementaryOcr", event.target.checked)} />
              <span>Supplementary OCR</span>
            </label>}
            <Field label="Recognition confidence">
              <input
                type="number"
                min="0"
                max="1"
                step=".01"
                value={n(option(task, "characterConfidence", 0.35))}
                onChange={(e) => set("characterConfidence", Number(e.target.value))}
              />
            </Field>
            <Field label="Recognition FPS per plate">
              <input
                type="number"
                min="0"
                max="30"
                value={n(option(task, "characterMaxFps", 4))}
                onChange={(e) => set("characterMaxFps", Number(e.target.value))}
              />
            </Field>
          </div>
        </div>}
        {sectionTab === "tracking" && <div className="processing-option-section tracking-section">
          <div className="processing-section-head">
            <div><b>ردیابی و ثبت سابقه پلاک</b></div>
          </div>
          <div className="task-fields">
            <Field label="فاصلهٔ ثبت تشخیص تکراری (ثانیه)" hint="۰ یعنی بدون محدودیت"><input type="number" min="0" max="3600" value={n(option(task, "eventCooldownSeconds", 60))} onChange={e => set("eventCooldownSeconds", Number(e.target.value))} /></Field>
            <Field label="Max processing FPS"><input type="number" min="1" max="60" value={task.maxFps} onChange={(e) => onChange({ ...task, maxFps: Number(e.target.value) })} /></Field>
            <Field label="Threads"><input type="number" min="1" max="16" value={task.threads} onChange={(e) => onChange({ ...task, threads: Number(e.target.value) })} /></Field>
            <Field label="Track max misses"><input type="number" min="1" max="60" value={n(option(task, "trackMaxMisses", 6))} onChange={(e) => set("trackMaxMisses", Number(e.target.value))} /></Field>
          </div>
        </div>}
        </>
      )}
      {palm && (
        <>
          {sectionTab === "detection" && <div className="processing-option-section palm-section">
            <div className="processing-section-head">
              <div><b>۱. تشخیص کف دست</b></div>
              <Toggle checked={task.enabled} onChange={(value) => onChange({ ...task, enabled: value })} />
            </div>
            <div className="task-fields">
              <ModelSelect label="Detection model" value={s(option(task, "detectorModelFile", "palm_blazepalm_full.onnx"))} onChange={(value) => setModel(value, "palmDetection")} models={models} capability="palmDetection" wide />
              <InputSizeSelect task={task} models={models} capability="palmDetection" fallback={192} onChange={(value) => set("detectorInputSize", value)} />
              <Field label="Detection confidence"><input type="number" min="0" max="1" step=".01" value={n(option(task, "detectionConfidence", .55))} onChange={(e) => set("detectionConfidence", Number(e.target.value))} /></Field>
              <Field label="NMS IoU"><input type="number" min="0" max="1" step=".01" value={n(option(task, "nmsIoU", .30))} onChange={(e) => set("nmsIoU", Number(e.target.value))} /></Field>
              <Field label="Max hands"><input type="number" min="1" max="20" value={n(option(task, "maxHands", 2))} onChange={(e) => set("maxHands", Number(e.target.value))} /></Field>
            </div>
          </div>}
          {sectionTab === "recognition" && <div className="processing-option-section palm-section">
            <div className="processing-section-head">
              <div><b>۲. شناسایی کف دست</b></div>
              <Toggle checked={Boolean(option(task, "recognitionEnabled", true))} onChange={(value) => set("recognitionEnabled", value)} />
            </div>
            <div className="task-fields">
              <ModelSelect label="Recognition model" value={s(option(task, "recognitionModelFile", "palm_ccnet.onnx"))} onChange={(value) => setModel(value, "palmRecognition")} models={models} capability="palmRecognition" wide />
              <Field label="Recognition input size"><input type="number" min="32" max="1024" value={n(option(task, "recognitionInputSize", 128))} onChange={(e) => set("recognitionInputSize", Number(e.target.value))} /></Field>
              <Field label="Known-person threshold"><input type="number" min="0" max="1" step=".01" value={n(option(task, "recognitionThreshold", .55))} onChange={(e) => set("recognitionThreshold", Number(e.target.value))} /></Field>
              <Field label="Unknown match threshold"><input type="number" min="0" max="1" step=".01" value={n(option(task, "unknownMatchThreshold", .35))} onChange={(e) => set("unknownMatchThreshold", Number(e.target.value))} /></Field>
            </div>
          </div>}
          {sectionTab === "tracking" && <div className="processing-option-section tracking-section">
            <div className="processing-section-head"><div><b>ردیابی و ثبت سابقه</b></div></div>
            <div className="task-fields">
              <Field label="فاصلهٔ ثبت تشخیص تکراری (ثانیه)" hint="۰ یعنی بدون محدودیت"><input type="number" min="0" max="3600" value={n(option(task, "eventCooldownSeconds", 60))} onChange={e => set("eventCooldownSeconds", Number(e.target.value))} /></Field>
              <Field label="Max processing FPS"><input type="number" min="1" max="60" value={task.maxFps} onChange={(e) => onChange({ ...task, maxFps: Number(e.target.value) })} /></Field>
              <Field label="Threads"><input type="number" min="1" max="16" value={task.threads} onChange={(e) => onChange({ ...task, threads: Number(e.target.value) })} /></Field>
              <Field label="History record confidence"><input type="number" min="0" max="1" step=".01" value={n(option(task, "recordConfidence", .55))} onChange={(e) => set("recordConfidence", Number(e.target.value))} /></Field>
              <Field label="Tracking IoU"><input type="number" min="0" max="1" step=".01" value={n(option(task, "matchIou", .25))} onChange={(e) => set("matchIou", Number(e.target.value))} /></Field>
              <Field label="Track max misses"><input type="number" min="1" max="60" value={n(option(task, "trackMaxMisses", 10))} onChange={(e) => set("trackMaxMisses", Number(e.target.value))} /></Field>
            </div>
          </div>}
        </>
      )}
      {face && (
        <>
          {sectionTab === "detection" && <div className="processing-option-section face-section">
            <div className="processing-section-head">
              <div>
                <b>۲. تشخیص چهره</b>
              </div>
              <Toggle
                checked={task.enabled}
                onChange={(value) => onChange({ ...task, enabled: value })}
              />
            </div>
            <div className="task-fields">
              <ModelSelect
                label="Detection model"
                value={s(
                  option(task, "modelFile", "face_yunet_2023mar.hshmodel"),
                )}
                onChange={(value) => setModel(value, "faceDetection")}
                models={models}
                capability="faceDetection"
                wide
              />
              <InputSizeSelect
                task={task}
                models={models}
                capability="faceDetection"
                fallback={640}
                onChange={(value) => set("inputSize", value)}
              />
              <Field label="Preprocessing">
                <select
                  value={s(option(task, "preprocessing", "None"))}
                  onChange={(e) => set("preprocessing", e.target.value)}
                >
                  <option>None</option>
                  <option>Standard</option>
                  <option>Advanced</option>
                </select>
              </Field>
              <Field label="Detection confidence">
                <input
                  type="number"
                  min="0"
                  max="1"
                  step=".01"
                  value={n(option(task, "confidence", 0.8))}
                  onChange={(e) => set("confidence", Number(e.target.value))}
                />
              </Field>
              <Field label="NMS IoU">
                <input
                  type="number"
                  min="0"
                  max="1"
                  step=".01"
                  value={n(option(task, "nmsThreshold", 0.3))}
                  onChange={(e) => set("nmsThreshold", Number(e.target.value))}
                />
              </Field>
              <Field label="Max candidate faces">
                <input
                  type="number"
                  min="1"
                  max="10000"
                  value={n(option(task, "topK", 5000))}
                  onChange={(e) => set("topK", Number(e.target.value))}
                />
              </Field>
            </div>
          </div>}
          {sectionTab === "recognition" && <div className="processing-option-section identification-section">
            <div className="processing-section-head">
              <div>
                <b>۳. شناسایی چهره</b>
              </div>
              <Toggle
                checked={Boolean(option(task, "recognitionEnabled", true))}
                onChange={(value) => set("recognitionEnabled", value)}
              />
            </div>
            <div className="task-fields">
              <ModelSelect
                label="Recognition model (SFace)"
                value={s(
                  option(
                    task,
                    "recognitionModelFile",
                    "face_recognition_sface.hshmodel",
                  ),
                )}
                onChange={(value) => set("recognitionModelFile", value)}
                models={models}
                capability="faceRecognition"
                wide
              />
              <Field label="Known-person threshold">
                <input
                  type="number"
                  min="0"
                  max="1"
                  step=".01"
                  value={n(option(task, "recognitionThreshold", 0.4))}
                  onChange={(e) =>
                    set("recognitionThreshold", Number(e.target.value))
                  }
                />
              </Field>
              <Field label="Unknown-person match threshold">
                <input
                  type="number"
                  min="0"
                  max="1"
                  step=".01"
                  value={n(option(task, "unknownMatchThreshold", 0.35))}
                  onChange={(e) =>
                    set("unknownMatchThreshold", Number(e.target.value))
                  }
                />
              </Field>
            </div>
          </div>}
          {sectionTab === "tracking" && <div className="processing-option-section tracking-section">
            <div className="processing-section-head">
              <div>
                <b>ردیابی و ثبت سابقه</b>
              </div>
            </div>
            <div className="task-fields">
              <Field label="فاصلهٔ ثبت تشخیص تکراری (ثانیه)" hint="۰ یعنی بدون محدودیت"><input type="number" min="0" max="3600" value={n(option(task, "eventCooldownSeconds", 60))} onChange={e => set("eventCooldownSeconds", Number(e.target.value))} /></Field>
              <Field label="Max processing FPS">
                <input
                  type="number"
                  min="1"
                  max="60"
                  value={task.maxFps}
                  onChange={(e) =>
                    onChange({ ...task, maxFps: Number(e.target.value) })
                  }
                />
              </Field>
              <Field label="Threads">
                <input
                  type="number"
                  min="1"
                  max="16"
                  value={task.threads}
                  onChange={(e) =>
                    onChange({ ...task, threads: Number(e.target.value) })
                  }
                />
              </Field>
              <Field label="History record confidence">
                <input
                  type="number"
                  min="0"
                  max="1"
                  step=".01"
                  value={n(option(task, "recordConfidence", 0.8))}
                  onChange={(e) =>
                    set("recordConfidence", Number(e.target.value))
                  }
                />
              </Field>
              <Field label="Tracking IoU">
                <input
                  type="number"
                  min="0"
                  max="1"
                  step=".01"
                  value={n(option(task, "matchIou", 0.25))}
                  onChange={(e) => set("matchIou", Number(e.target.value))}
                />
              </Field>
              <Field label="Track max misses">
                <input
                  type="number"
                  min="1"
                  max="60"
                  value={n(option(task, "trackMaxMisses", 10))}
                  onChange={(e) => set("trackMaxMisses", Number(e.target.value))}
                />
              </Field>
            </div>
          </div>}
        </>
      )}
      </>}
    </div>
  );
}

function LivePreview({ camera }: { camera?: CameraStatus }) {
  const videoRef = useRef<HTMLVideoElement>(null);
  const [mode, setMode] = useState<"snapshot" | "webrtc">("snapshot");
  const [error, setError] = useState("");
  const session = useRef<string>();
  const pc = useRef<RTCPeerConnection>();
  const [stamp, setStamp] = useState(Date.now());
  const activeCamera = camera?.enabled === false ? undefined : camera;
  useEffect(
    () => () => {
      pc.current?.close();
      if (session.current) void api.closeWebRtc(session.current);
    },
    [],
  );
  const start = async () => {
    if (!activeCamera?.id || !videoRef.current) return;
    setError("");
    try {
      const connection = new RTCPeerConnection();
      pc.current = connection;
      connection.addTransceiver("video", { direction: "recvonly" });
      connection.ontrack = (e) => {
        if (videoRef.current && e.track.kind === "video")
          videoRef.current.srcObject = e.streams[0] ?? new MediaStream([e.track]);
      };
      const offer = await connection.createOffer();
      await connection.setLocalDescription(offer);
      const answer = await api.webRtcOffer(activeCamera.id, {
        type: "offer",
        sdp: offer.sdp ?? "",
      });
      await connection.setRemoteDescription({
        type: answer.type as RTCSdpType,
        sdp: answer.sdp,
      });
      session.current = answer.sessionId;
      setMode("webrtc");
    } catch (e) {
      setError(e instanceof Error ? e.message : "WebRTC برقرار نشد.");
      setMode("snapshot");
    }
  };
  return (
    <section className="panel live-panel">
      <div className="panel-head compact">
        <div>
          <h3>پیش‌نمایش</h3>
          <span>
            {mode === "webrtc"
              ? "WebRTC · stream کامپوزیت‌شده"
              : "Snapshot · آخرین فریم"}
          </span>
        </div>
        <div className="preview-controls">
          <button
            className={`preview-mode ${mode === "webrtc" ? "active" : ""}`}
            onClick={start}
          >
            <Video size={15} /> WebRTC
          </button>
          <button className="icon-button" onClick={() => setStamp(Date.now())}>
            <RefreshCw size={16} />
          </button>
        </div>
      </div>
      <div className="video-frame">
        {mode === "webrtc" ? (
          <video ref={videoRef} autoPlay muted playsInline />
        ) : activeCamera?.id ? (
          <img
            src={api.snapshotUrl(activeCamera.id) + `&t=${stamp}`}
            alt="camera snapshot"
          />
        ) : (
          <div className="video-empty">
            <Camera size={34} />
            <span>دوربینی انتخاب نشده</span>
          </div>
        )}
        {!activeCamera?.running && (
          <div className="video-overlay">
            <Pause size={17} /> دوربین متوقف است
          </div>
        )}
      </div>
      {error && (
        <div className="preview-error">
          <AlertTriangle size={15} />
          {error}
        </div>
      )}
    </section>
  );
}

function Faces() {
  const confirmDelete = useConfirmDelete();
  const people = usePeople();
  const palmPeopleSummary = usePalmPeopleSummary();
  const health = useQueryClient();
  const [selected, setSelected] = useState<string>();
  const [name, setName] = useState("");
  const [search, setSearch] = useState("");
  const [group, setGroup] = useState(true);
  const [bulkSelected, setBulkSelected] = useState<Set<string>>(new Set());
  const [similarOpen, setSimilarOpen] = useState(false);
  const [palmSimilarOpen, setPalmSimilarOpen] = useState(false);
  const create = useMutation({
    mutationFn: api.createPerson,
    onSuccess: async (person) => {
      await health.invalidateQueries({ queryKey: keys.people, refetchType: "active" });
      setSelected(person.id);
      setName("");
    },
  });
  const rename = useMutation({
    mutationFn: ({ id, name }: { id: string; name: string }) =>
      api.renamePerson(id, name),
    onSuccess: () => health.invalidateQueries({ queryKey: keys.people, refetchType: "active" }),
  });
  const remove = useMutation({
    mutationFn: api.deletePerson,
    onSuccess: async () => {
      setSelected(undefined);
      await health.invalidateQueries({ queryKey: keys.people, refetchType: "active" });
    },
  });
  const removeMany = useMutation({
    mutationFn: (personIds: string[]) => api.deletePeople(personIds),
    onSuccess: async (_, personIds) => {
      if (selected && personIds.includes(selected)) setSelected(undefined);
      setBulkSelected(new Set());
      await health.invalidateQueries({ queryKey: keys.people, refetchType: "active" });
      await health.invalidateQueries({ queryKey: ["palm-people-summary"], refetchType: "active" });
    },
  });
  const toggleBulkPerson = (personId: string) => {
    setBulkSelected((current) => {
      const next = new Set(current);
      if (next.has(personId)) next.delete(personId);
      else next.add(personId);
      return next;
    });
  };
  const bulkCheckbox = (person: FaceIdentity) => (
    <input
      className="person-bulk-checkbox"
      type="checkbox"
      checked={bulkSelected.has(person.id)}
      aria-label={`انتخاب ${person.name}`}
      onClick={(event) => event.stopPropagation()}
      onChange={() => toggleBulkPerson(person.id)}
    />
  );
  const normalizedSearch = search.trim().toLocaleLowerCase();
  const filtered =
    people.data?.filter((person) => {
      if (!normalizedSearch) return true;
      return (
        person.name.toLocaleLowerCase().includes(normalizedSearch) ||
        String(person.personNumber).includes(normalizedSearch)
      );
    }) ?? [];
  const palmCounts = useMemo(
    () => new Map((palmPeopleSummary.data ?? []).map((item) => [item.personId, item.sampleCount])),
    [palmPeopleSummary.data],
  );
  const flatSamples = filtered.flatMap((person) =>
    person.samples.map((sample) => ({ person, sample })),
  );
  const palmOnlyPeople = filtered.filter(
    (person) => person.samples.length === 0 && (palmCounts.get(person.id) ?? 0) > 0,
  );
  return (
    <>
      <PageHead
        title="مدیریت افراد"
        action={
          <div className="page-actions">
            <div className="search-box">
              <Search size={17} />
              <input
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                placeholder="جست‌وجوی نام یا شماره"
              />
            </div>
            <Button
              variant="soft"
              icon={UsersRound}
              onClick={() => setSimilarOpen(true)}
            >
              Face similar samples
            </Button>
            <Button variant="soft" icon={Hand} onClick={() => setPalmSimilarOpen(true)}>
              Palm similar samples
            </Button>
            {bulkSelected.size > 0 && (
              <ActionBar><Button
                variant="danger"
                icon={Trash2}
                disabled={removeMany.isPending}
                onClick={async () => {
                  const names = (people.data ?? [])
                    .filter((person) => bulkSelected.has(person.id))
                    .map((person) => person.name)
                    .slice(0, 5);
                  const suffix = bulkSelected.size > names.length ? " و افراد دیگر" : "";
                  if (await confirmDelete(`حذف ${bulkSelected.size} فرد به‌همراه نمونه‌های چهره، کف‌دست و پلاک انجام شود؟\n\n${names.join("، ")}${suffix}`))
                    removeMany.mutate([...bulkSelected]);
                }}
              >
                حذف گروهی ({bulkSelected.size})
              </Button></ActionBar>
            )}
          </div>
        }
      />
      {removeMany.error instanceof Error && (
        <div className="preview-error">
          <AlertTriangle size={15} />
          حذف گروهی انجام نشد: {removeMany.error.message}
        </div>
      )}
      <div className="faces-layout">
        <section className="panel people-panel">
          <div className="panel-head compact">
            <div>
              <h3>People / Samples</h3>
              <span>
                {filtered.length} شخص ·{" "}
                {filtered.reduce((sum, item) => sum + item.samples.length, 0)}{" "}
                نمونه
              </span>
            </div>
            <label className="check-inline">
              <input
                type="checkbox"
                checked={group}
                onChange={(e) => setGroup(e.target.checked)}
              />{" "}
              Group by person
            </label>
          </div>
          <div className={`person-list ${group ? "grouped" : ""}`}>
            {group
              ? filtered.map((person) => (
                  <button
                    key={person.id}
                    className={`person-row ${selected === person.id ? "selected" : ""}`}
                    onClick={() => setSelected(person.id)}
                  >
                    <div
                      className={`person-avatar ${person.isUnknown ? "unknown" : ""}`}
                    >
                      {person.isUnknown ? "?" : person.name.slice(0, 1)}
                    </div>
                    <div>
                      <div className="person-row-name">{bulkCheckbox(person)}<b>{person.name}</b></div>
                      <span>
                        #{String(person.personNumber).padStart(4, "0")} · چهره {person.samples.length}/10 · کف‌دست {palmCounts.get(person.id) ?? 0}/10
                      </span>
                    </div>
                    <ChevronLeft size={15} />
                  </button>
                ))
              : <>
                  {flatSamples.map(({ person, sample }) => (
                    <button
                      key={sample.id}
                      className={`person-row ${selected === person.id ? "selected" : ""}`}
                      onClick={() => setSelected(person.id)}
                    >
                      <div className={`person-avatar ${person.isUnknown ? "unknown" : ""}`}>
                        {person.isUnknown ? "?" : person.name.slice(0, 1)}
                      </div>
                      <div>
                        <div className="person-row-name">{bulkCheckbox(person)}<b>{person.name} · Sample {sample.sampleNumber}</b></div>
                        <span>
                          #{String(person.personNumber).padStart(4, "0")} · چهره · {sample.originalFileName || "Image missing"}
                        </span>
                      </div>
                      <ChevronLeft size={15} />
                    </button>
                  ))}
                  {palmOnlyPeople.map((person) => (
                    <button
                      key={`palm:${person.id}`}
                      className={`person-row ${selected === person.id ? "selected" : ""}`}
                      onClick={() => setSelected(person.id)}
                    >
                      <div className={`person-avatar ${person.isUnknown ? "unknown" : ""}`}>
                        {person.isUnknown ? "?" : person.name.slice(0, 1)}
                      </div>
                      <div>
                        <div className="person-row-name">{bulkCheckbox(person)}<b>{person.name}</b></div>
                        <span>#{String(person.personNumber).padStart(4, "0")} · کف‌دست {palmCounts.get(person.id)}/10</span>
                      </div>
                      <ChevronLeft size={15} />
                    </button>
                  ))}
                </>}
            {(!filtered.length || (!group && !flatSamples.length && !palmOnlyPeople.length)) && (
              <Empty
                icon={UserRound}
                title="فردی پیدا نشد"
                text="از فرم پایین یک شخص بسازید یا فیلتر جست‌وجو را تغییر دهید."
              />
            )}
          </div>
          <div className="create-person">
            <input
              value={name}
              onChange={(e) => setName(e.target.value)}
              onKeyDown={(e) =>
                e.key === "Enter" && name.trim() && create.mutate(name.trim())
              }
              placeholder="نام شخص جدید"
            />
            <ActionBar><Button
              icon={Plus}
              onClick={() => name.trim() && create.mutate(name.trim())}
              disabled={create.isPending || !name.trim()}
            >
              افزودن شخص
            </Button></ActionBar>
          </div>
          {create.error instanceof Error && (
            <div className="preview-error">
              <AlertTriangle size={15} />
              {create.error.message}
            </div>
          )}
        </section>
        <section className="person-detail">
          {selected ? (
            <PersonDetail
              id={selected}
              people={people.data ?? []}
              onRename={(next) => rename.mutateAsync({ id: selected, name: next })}
              onDelete={async () => {
                if (await confirmDelete("این شخص و تمام نمونه‌های چهرهٔ او حذف شود؟")) {
                  remove.mutate(selected);
                }
              }}
              renamePending={rename.isPending}
              renameError={rename.error instanceof Error ? rename.error.message : undefined}
              deleteError={remove.error instanceof Error ? remove.error.message : undefined}
            />
          ) : (
            <div className="panel editor-placeholder">
              <UsersRound size={35} />
              <b>یک شخص را انتخاب کنید</b>

            </div>
          )}
        </section>
      </div>
      {similarOpen && (
        <SimilarityDialog
          people={people.data ?? []}
          onClose={() => setSimilarOpen(false)}
        />
      )}
      {palmSimilarOpen && <PalmSimilarityDialog onClose={() => setPalmSimilarOpen(false)} />}
    </>
  );
}
function PersonDetail({
  id,
  people,
  onRename,
  onDelete,
  renamePending = false,
  renameError,
  deleteError,
}: {
  id: string;
  people: FaceIdentity[];
  onRename: (name: string) => Promise<void>;
  onDelete: () => void;
  renamePending?: boolean;
  renameError?: string;
  deleteError?: string;
}) {
  const confirmDelete = useConfirmDelete();
  const samples = usePersonSamples(id);
  const palmSamples = usePersonPalmSamples(id);
  const plates = usePersonPlates(id);
  const client = useQueryClient();
  const person = people.find((item) => item.id === id);
  const [edit, setEdit] = useState(false);
  const [nextName, setNextName] = useState(person?.name ?? "");
  const [activeTab, setActiveTab] = useState<"face" | "palm" | "plate">("face");
  const [moveSample, setMoveSample] = useState<string>();
  const [uploadNotice, setUploadNotice] = useState("");
  const [uploadError, setUploadError] = useState("");
  useEffect(() => {
    setNextName(person?.name ?? "");
    setEdit(false);
    setActiveTab("face");
  }, [id, person?.name]);
  const upload = useMutation({
    mutationFn: (file: File) => api.uploadSample(id, file),
  });
  const del = useMutation({
    mutationFn: api.deleteSample,
    onSuccess: () => {
      void samples.refetch();
      void client.invalidateQueries({ queryKey: keys.people });
    },
  });
  if (!person) return <ErrorBox message="شخص انتخاب‌شده دیگر وجود ندارد." />;
  const uploadFiles = async (files: FileList | null) => {
    if (!files) return;
    const selectedFiles = Array.from(files);
    if (!selectedFiles.length) return;
    setUploadNotice("");
    setUploadError("");
    let imported = 0;
    let failed = 0;
    for (const file of selectedFiles) {
      try {
        await upload.mutateAsync(file);
        imported += 1;
      } catch {
        failed += 1;
      }
    }
    await samples.refetch();
    await client.invalidateQueries({ queryKey: keys.people, refetchType: "active" });
    setUploadNotice(`${imported} تصویر وارد شد${failed ? `؛ ${failed} مورد ناموفق بود` : ""}.`);
    if (failed) setUploadError("برخی فایل‌ها توسط سرویس پذیرفته نشدند یا چهرهٔ معتبر نداشتند.");
  };
  return (
    <div className="editor-stack">
      <section className="panel person-title">
        <div className="person-title-main">
          <div
            className={`person-avatar large ${person.isUnknown ? "unknown" : ""}`}
          >
            {person.isUnknown ? "?" : person.name.slice(0, 1)}
          </div>
          <div>
            {edit ? (
              <div className="edit-name">
                <input
                  value={nextName}
                  onChange={(e) => setNextName(e.target.value)}
                />
                <ActionBar><Button
                  variant="soft"
                  icon={Save}
                  disabled={renamePending}
                  onClick={() => {
                    const value = nextName.trim();
                    if (!value) return;
                    void onRename(value)
                      .then(() => setEdit(false))
                      .catch(() => undefined);
                  }}
                >
                  ثبت نام
                </Button></ActionBar>
              </div>
            ) : (
              <h2>{person.name}</h2>
            )}
            <span>
              Person #{String(person.personNumber).padStart(4, "0")} ·{" "}
              {person.isUnknown ? "Unknown auto-enrollment" : "Named identity"}{" "}
              · {fmtDate(person.createdAtUtc)}
            </span>
          </div>
        </div>
        <ActionBar>
          {!edit && <Button
            variant="soft"
            icon={Pencil}
            onClick={() => {
              setNextName(person.name);
              setEdit(true);
            }}
          >
            Rename
          </Button>}
          {edit && <Button variant="ghost" onClick={() => setEdit(false)}>انصراف</Button>}
          <Button variant="danger" icon={Trash2} onClick={onDelete}>
            حذف شخص
          </Button>
        </ActionBar>
      </section>
      {(renameError || deleteError) && (
        <div className="preview-error">
          <AlertTriangle size={15} />
          {renameError ?? deleteError}
        </div>
      )}
      <section className="panel modality-tabs">
        <div className="tab-bar">
          <button className={activeTab === "face" ? "active" : ""} onClick={() => setActiveTab("face")}>
            چهره <small>{person.samples.length}</small>
          </button>
          <button className={activeTab === "palm" ? "active" : ""} onClick={() => setActiveTab("palm")}>
            پالم <small>{palmSamples.data?.length ?? 0}</small>
          </button>
          <button className={activeTab === "plate" ? "active" : ""} onClick={() => setActiveTab("plate")}>
            پلاک <small>{plates.data?.length ?? 0}</small>
          </button>
        </div>
      </section>
      {activeTab === "face" && <section className="panel">
        <div className="panel-head">
          <div>
            <h3>نمونه‌های این شخص</h3>
            <span>حداکثر ۱۰ نمونه</span>
          </div>
          <ActionBar>
            <label className="button primary upload-button">
              <Plus size={16} />
              افزودن تصویر
              <input
                type="file"
                accept="image/*"
                multiple
                disabled={upload.isPending}
                onChange={(e) => {
                  void uploadFiles(e.target.files);
                  e.currentTarget.value = "";
                }}
              />
            </label>
            <label className="button soft upload-button">
              <FolderOpen size={16} />
              Import folder
              <input
                {...({ webkitdirectory: "", directory: "" } as Record<string, string>)}
                type="file"
                accept="image/*"
                multiple
                disabled={upload.isPending}
                onChange={(e) => {
                  void uploadFiles(e.target.files);
                  e.currentTarget.value = "";
                }}
              />
            </label>
          </ActionBar>
        </div>
        {(uploadNotice || uploadError) && (
          <div className={uploadError ? "preview-error" : "preview-note"}>
            {uploadError ? <AlertTriangle size={15} /> : <CheckCircle2 size={15} />}
            {uploadError || uploadNotice}
          </div>
        )}
        {samples.isLoading ? (
          <Loading />
        ) : (
          <div className="sample-grid detailed-samples"><RecordActionScope key={id}>
            {(samples.data ?? []).map((sample) => (
              <SampleCard
                key={sample.id}
                sample={sample}
                people={people}
                moveSample={moveSample === sample.id ? sample.id : undefined}
                onMove={(target) => {
                  void api.moveSample(sample.id, target).then(() => {
                    setMoveSample(undefined);
                    void samples.refetch();
                    void client.invalidateQueries({ queryKey: keys.people, refetchType: "active" });
                  });
                }}
                onStartMove={() => setMoveSample(sample.id)}
                onDelete={async () => {
                  if (await confirmDelete("این نمونه حذف شود؟")) del.mutate(sample.id);
                }}
              />
            ))}
            {!samples.data?.length && (
              <Empty
                icon={UserRound}
                title="نمونه‌ای ثبت نشده"
                text="برای enrollment یک یا چند تصویر چهره انتخاب کنید."
              />
            )}
          </RecordActionScope></div>
        )}
      </section>}
      {activeTab === "palm" && (
        <PalmSamplesPanel id={id} people={people} samples={palmSamples.data ?? []} loading={palmSamples.isLoading} client={client} />
      )}
      {activeTab === "plate" && (
        <PlatesPanel personId={id} plates={plates.data ?? []} loading={plates.isLoading} client={client} />
      )}
    </div>
  );
}
function PalmSamplesPanel({
  id,
  people,
  samples,
  loading,
  client,
}: {
  id: string;
  people: FaceIdentity[];
  samples: PalmSample[];
  loading: boolean;
  client: ReturnType<typeof useQueryClient>;
}) {
  const confirmDelete = useConfirmDelete();
  const settings = useSettings();
  const palmTask = settings.data?.detection.cameras
    .flatMap((camera) => camera.rois.flatMap((roi) => roi.processing))
    .find((task) => task.enabled && task.type.toLocaleLowerCase() === "palm");
  const palmEnrollmentReady = !settings.data || Boolean(palmTask);
  const [moveSample, setMoveSample] = useState<string>();
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const upload = useMutation({ mutationFn: (file: File) => api.uploadPalmSample(id, file) });
  const del = useMutation({
    mutationFn: api.deletePalmSample,
    onSuccess: () => {
      void client.invalidateQueries({ queryKey: ["palm-samples", id] });
      void client.invalidateQueries({ queryKey: ["palm-people-summary"] });
      void client.invalidateQueries({ queryKey: keys.people });
    },
  });
  const uploadFiles = async (files: FileList | null) => {
    const selectedFiles = files ? Array.from(files) : [];
    if (!selectedFiles.length) return;
    setNotice("");
    setError("");
    let imported = 0;
    for (const file of selectedFiles) {
      try { await upload.mutateAsync(file); imported += 1; } catch { setError("برخی فایل‌های پالم پذیرفته نشدند."); }
    }
    await client.invalidateQueries({ queryKey: ["palm-samples", id] });
    await client.invalidateQueries({ queryKey: ["palm-people-summary"] });
    await client.invalidateQueries({ queryKey: keys.people, refetchType: "active" });
    setNotice(`${imported} نمونهٔ پالم وارد شد.`);
  };
  return (
    <section className="panel">
      <div className="panel-head">
        <div><h3>نمونه‌های پالم</h3><span>حداکثر ۱۰ نمونه برای هر فرد</span></div>
        <ActionBar>
          <label className="button primary upload-button"><Plus size={16} /> افزودن تصویر
            <input type="file" accept="image/*" multiple disabled={!palmEnrollmentReady || upload.isPending} onChange={(e) => { void uploadFiles(e.target.files); e.currentTarget.value = ""; }} />
          </label>
          <label className="button soft upload-button"><FolderOpen size={16} /> Import folder
            <input {...({ webkitdirectory: "", directory: "" } as Record<string, string>)} type="file" accept="image/*" multiple disabled={!palmEnrollmentReady || upload.isPending} onChange={(e) => { void uploadFiles(e.target.files); e.currentTarget.value = ""; }} />
          </label>
        </ActionBar>
      </div>
      {settings.isFetched && !palmEnrollmentReady && (
        <div className="preview-error">
          <AlertTriangle size={15} />
          license پالم معتبر است، اما هیچ task فعال Palm در تنظیمات وجود ندارد؛ ابتدا Palm processing را در تنظیمات یک ROI فعال کنید.
        </div>
      )}
      {(notice || error) && <div className={error ? "preview-error" : "preview-note"}><AlertTriangle size={15} />{error || notice}</div>}
      {loading ? <Loading /> : <div className="sample-grid detailed-samples"><RecordActionScope key={id}>
        {samples.map((sample) => <PalmSampleCard key={sample.id} sample={sample} people={people} moving={moveSample === sample.id} onStartMove={() => setMoveSample(sample.id)} onMove={async (target) => { await api.movePalmSample(sample.id, target); setMoveSample(undefined); await client.invalidateQueries({ queryKey: ["palm-samples", id] }); await client.invalidateQueries({ queryKey: ["palm-people-summary"] }); await client.invalidateQueries({ queryKey: keys.people, refetchType: "active" }); }} onDelete={async () => { if (await confirmDelete("این نمونهٔ پالم حذف شود؟")) del.mutate(sample.id); }} />)}
        {!samples.length && <Empty icon={UserRound} title="نمونهٔ پالم برای این فرد ثبت نشده" />}
      </RecordActionScope></div>}
    </section>
  );
}
function PalmSampleCard({
  sample,
  people,
  moving,
  onStartMove,
  onMove,
  onDelete,
}: {
  sample: PalmSample;
  people: FaceIdentity[];
  moving: boolean;
  onStartMove: () => void;
  onMove: (target: string) => Promise<void>;
  onDelete: () => void;
}) {
  return <div className="sample-card selectable-record">
    <IdentitySampleImage imageUrl={api.palmSampleImageUrl(sample.id)} alt={sample.originalFileName} />
    <div><b>Sample {sample.sampleNumber} · #{sample.personNumber}</b><span title={sample.originalFileName}>{sample.originalFileName || "Image missing"}</span><small>confidence {fmt(sample.detectionConfidence, 2)} · {fmtDate(sample.createdAtUtc)}</small>
      <RecordActions id={sample.id} label={`Sample ${sample.sampleNumber}`}><Button variant="soft" icon={Move} onClick={onStartMove}>انتقال نمونه</Button><Button variant="danger" icon={Trash2} onClick={onDelete}>حذف نمونه</Button>{moving && <select defaultValue="" onChange={(e) => { const target = people.find((item) => item.id === e.target.value); if (target && window.confirm(`نمونه به ${target.name} منتقل شود؟`)) void onMove(target.id); }}><option value="">انتخاب مقصد</option>{people.filter((item) => item.id !== sample.personId && !item.isUnknown).map((item) => <option key={item.id} value={item.id}>#{item.personNumber} {item.name}</option>)}</select>}</RecordActions>
    </div>
  </div>;
}
function PlatesPanel({
  personId,
  plates,
  loading,
  client,
}: {
  personId: string;
  plates: PersonPlate[];
  loading: boolean;
  client: ReturnType<typeof useQueryClient>;
}) {
  const confirmDelete = useConfirmDelete();
  const [plateText, setPlateText] = useState("");
  const [notes, setNotes] = useState("");
  const [primary, setPrimary] = useState(false);
  const add = useMutation({
    mutationFn: () => api.addPersonPlate(personId, { plateText, isPrimary: primary, notes }),
    onSuccess: () => { setPlateText(""); setNotes(""); setPrimary(false); void client.invalidateQueries({ queryKey: ["person-plates", personId] }); },
  });
  const remove = useMutation({ mutationFn: api.deletePersonPlate, onSuccess: () => void client.invalidateQueries({ queryKey: ["person-plates", personId] }) });
  return <section className="panel">
    <div className="panel-head"><div><h3>پلاک‌های این شخص</h3></div></div>
    <div className="plate-form"><input value={plateText} onChange={(e) => setPlateText(e.target.value)} placeholder="شماره پلاک" /><input value={notes} onChange={(e) => setNotes(e.target.value)} placeholder="یادداشت" /><label className="check-inline"><input type="checkbox" checked={primary} onChange={(e) => setPrimary(e.target.checked)} /> پلاک اصلی</label><ActionBar><Button icon={Plus} disabled={!plateText.trim() || add.isPending} onClick={() => add.mutate()}>افزودن پلاک</Button></ActionBar></div>
    {add.error instanceof Error && <div className="preview-error"><AlertTriangle size={15} />{add.error.message}</div>}
    {loading ? <Loading /> : <div className="plate-list"><RecordActionScope key={personId}>{plates.map((plate) => <div className="plate-row selectable-record" key={plate.id}><div><b>{plate.plateText}</b><span>{plate.isPrimary ? "پلاک اصلی" : "پلاک ثانویه"}{plate.notes ? ` · ${plate.notes}` : ""}</span></div><RecordActions id={plate.id} label={plate.plateText}><Button variant="danger" icon={Trash2} disabled={remove.isPending} onClick={async () => { if (await confirmDelete(`پلاک ${plate.plateText} حذف شود؟`)) remove.mutate(plate.id); }}>حذف پلاک</Button></RecordActions></div>)}{!plates.length && <Empty icon={Database} title="پلاکی ثبت نشده" text="شمارهٔ پلاک این فرد را اضافه کنید." />}</RecordActionScope></div>}
  </section>;
}
function SampleCard({
  sample,
  people,
  moveSample,
  onMove,
  onStartMove,
  onDelete,
}: {
  sample: FaceSample;
  people: FaceIdentity[];
  moveSample?: string;
  onMove: (target: string) => void;
  onStartMove: () => void;
  onDelete: () => void;
}) {
  return (
    <div className="sample-card selectable-record">
      <FaceSampleImage sampleId={sample.id} alt={sample.originalFileName} />
      <div>
        <b>
          Sample {sample.sampleNumber} · #{sample.personNumber}
        </b>
        <span title={sample.originalFileName}>
          {sample.originalFileName || "legacy-image-missing.jpg"}
        </span>
        <small>
          confidence {fmt(sample.detectionConfidence, 2)} ·{" "}
          {fmtDate(sample.createdAtUtc)}
        </small>
        <RecordActions id={sample.id} label={`Sample ${sample.sampleNumber}`}>
          <Button variant="soft" icon={Move} onClick={onStartMove}>انتقال نمونه</Button>
          <Button variant="danger" icon={Trash2} onClick={onDelete}>حذف نمونه</Button>
          {moveSample && (
            <select
              defaultValue=""
              onChange={(e) => {
                const target = people.find((item) => item.id === e.target.value);
                if (!target) return;
                if (window.confirm(`نمونه به ${target.name} منتقل شود؟`)) {
                  onMove(target.id);
                }
              }}
            >
              <option value="">انتخاب مقصد</option>
              {people
                .filter(
                  (item) => item.id !== sample.personId && !item.isUnknown,
                )
                .map((item) => (
                  <option key={item.id} value={item.id}>
                    #{item.personNumber} {item.name}
                  </option>
                ))}
            </select>
          )}
        </RecordActions>
      </div>
    </div>
  );
}
function FaceSampleImage({
  sampleId,
  alt,
  className = "",
}: {
  sampleId: string;
  alt: string;
  className?: string;
}) {
  return <IdentitySampleImage imageUrl={api.sampleImageUrl(sampleId)} alt={alt} className={className} />;
}
function IdentitySampleImage({
  imageUrl,
  alt,
  className = "",
}: {
  imageUrl: string;
  alt: string;
  className?: string;
}) {
  const [src, setSrc] = useState<string>();
  const [missing, setMissing] = useState(false);
  useEffect(() => {
    let active = true;
    let objectUrl: string | undefined;
    setSrc(undefined);
    setMissing(false);
    void api.loadImage(imageUrl).then((url) => {
      objectUrl = url;
      if (active) setSrc(url);
      else URL.revokeObjectURL(url);
    }).catch(() => {
      if (active) setMissing(true);
    });
    return () => {
      active = false;
      if (objectUrl) URL.revokeObjectURL(objectUrl);
    };
  }, [imageUrl]);
  return (
    <div className={`face-image ${className} ${missing ? "missing" : ""}`}>
      {src ? <img src={src} alt={alt} /> : <><ImageOff size={20} /><span>{missing ? "Image missing" : "در حال بارگذاری تصویر…"}</span></>}
    </div>
  );
}
function SimilarityDialog({
  people,
  onClose,
}: {
  people: FaceIdentity[];
  onClose: () => void;
}) {
  const [threshold, setThreshold] = useState(0.4);
  const [different, setDifferent] = useState(false);
  const [pairs, setPairs] = useState<FaceSimilarityPair[]>();
  const [busy, setBusy] = useState(false);
  const client = useQueryClient();
  const check = async () => {
    setBusy(true);
    try {
      setPairs(await api.similar(threshold, different));
    } finally {
      setBusy(false);
    }
  };
  const merge = async (pair: FaceSimilarityPair) => {
    if (!confirm(`ادغام ${pair.right.personName} در ${pair.left.personName}؟`))
      return;
    await api.mergePeople(pair.left.personId, pair.right.personId);
    await client.invalidateQueries({ queryKey: keys.people, refetchType: "active" });
    await client.invalidateQueries({ queryKey: ["samples"] });
    await check();
  };
  return (
    <div className="modal-backdrop">
      <section className="modal-panel similarity-dialog"><ActionBarProvider>
        <div className="panel-head">
          <div>
            <h3>Similar face samples</h3>
          </div>
          <button className="icon-button" onClick={onClose}>
            <X size={18} />
          </button>
        </div>
        <div className="similar-toolbar">
          <Field label="Minimum similarity">
            <input
              type="number"
              min=".3"
              max=".99"
              step=".01"
              value={threshold}
              onChange={(e) => setThreshold(Number(e.target.value))}
            />
          </Field>
          <label className="check-field">
            <input
              type="checkbox"
              checked={different}
              onChange={(e) => setDifferent(e.target.checked)}
            />
            <span>Only different people</span>
          </label>
          <Button icon={Search} onClick={() => void check()}>
            {busy ? "در حال بررسی..." : "Check similarity"}
          </Button>
        </div>
        <div className="similar-results"><RecordActionScope>
          {pairs?.map((pair, index) => (
            <div
              className="similar-pair selectable-record"
              key={`${pair.left.id}-${pair.right.id}`}
            >
              <FaceSampleImage sampleId={pair.left.id} alt="left" />
              <div>
                <b>
                  {pair.left.personName} / sample {pair.left.sampleNumber}
                </b>
                <span>#{pair.left.personNumber}</span>
              </div>
              <strong>{pair.similarity.toFixed(3)}</strong>
              <FaceSampleImage sampleId={pair.right.id} alt="right" />
              <div>
                <b>
                  {pair.right.personName} / sample {pair.right.sampleNumber}
                </b>
                <span>#{pair.right.personNumber}</span>
              </div>
              <RecordActions id={`${pair.left.id}:${pair.right.id}`} label={`${pair.right.personName} ← ${pair.left.personName}`}><Button variant="soft" onClick={() => void merge(pair)}>
                ادغام در اولی
              </Button></RecordActions>
            </div>
          ))}
          {pairs && !pairs.length && (
            <Empty
              icon={CheckCircle2}
              title="جفت مشابهی پیدا نشد"
              text="threshold را کمتر کنید یا فیلتر افراد متفاوت را بردارید."
            />
          )}
          {!pairs && (
            <Empty
              icon={UsersRound}
              title="Similarity اجرا نشده"
              text="آستانه را انتخاب و Check را اجرا کنید."
            />
          )}
        </RecordActionScope></div>
        <div className="modal-foot">
          <span>{people.length} شخص در مقایسه</span>
          <ActionBar><Button variant="ghost" onClick={onClose}>
            بستن
          </Button></ActionBar>
        </div>
      <ActionBarOutlet /></ActionBarProvider></section>
    </div>
  );
}

function PalmSimilarityDialog({ onClose }: { onClose: () => void }) {
  const [threshold, setThreshold] = useState(0.4);
  const [different, setDifferent] = useState(false);
  const [pairs, setPairs] = useState<PalmSimilarityPair[]>();
  const [busy, setBusy] = useState(false);
  const client = useQueryClient();
  const check = async () => {
    setBusy(true);
    try { setPairs(await api.palmSimilar(threshold, different)); }
    finally { setBusy(false); }
  };
  const merge = async (pair: PalmSimilarityPair) => {
    if (!confirm(`ادغام ${pair.right.personName} در ${pair.left.personName}؟`)) return;
    await api.mergePeople(pair.left.personId, pair.right.personId);
    await client.invalidateQueries({ queryKey: keys.people, refetchType: "active" });
    await client.invalidateQueries({ queryKey: ["palm-people-summary"], refetchType: "active" });
    await check();
  };
  return (
    <div className="modal-backdrop">
      <section className="modal-panel similarity-dialog"><ActionBarProvider>
        <div className="panel-head">
          <div><h3>Similar palm samples</h3></div>
          <button className="icon-button" onClick={onClose}><X size={18} /></button>
        </div>
        <div className="similar-toolbar">
          <Field label="Minimum similarity"><input type="number" min=".3" max=".99" step=".01" value={threshold} onChange={(e) => setThreshold(Number(e.target.value))} /></Field>
          <label className="check-field"><input type="checkbox" checked={different} onChange={(e) => setDifferent(e.target.checked)} /><span>Only different people</span></label>
          <Button icon={Search} onClick={() => void check()}>{busy ? "در حال بررسی..." : "Check similarity"}</Button>
        </div>
        <div className="similar-results"><RecordActionScope>
          {pairs?.map((pair) => (
            <div className="similar-pair selectable-record" key={`${pair.left.id}-${pair.right.id}`}>
              <IdentitySampleImage imageUrl={api.palmSampleImageUrl(pair.left.id)} alt="left palm" />
              <div><b>{pair.left.personName} / sample {pair.left.sampleNumber}</b><span>#{pair.left.personNumber}</span></div>
              <strong>{pair.similarity.toFixed(3)}</strong>
              <IdentitySampleImage imageUrl={api.palmSampleImageUrl(pair.right.id)} alt="right palm" />
              <div><b>{pair.right.personName} / sample {pair.right.sampleNumber}</b><span>#{pair.right.personNumber}</span></div>
              <RecordActions id={`${pair.left.id}:${pair.right.id}`} label={`${pair.right.personName} ← ${pair.left.personName}`}><Button variant="soft" onClick={() => void merge(pair)}>ادغام در اولی</Button></RecordActions>
            </div>
          ))}
          {pairs && !pairs.length && <Empty icon={CheckCircle2} title="جفت مشابهی پیدا نشد" text="threshold را کمتر کنید یا فیلتر افراد متفاوت را بردارید." />}
          {!pairs && <Empty icon={Hand} title="Similarity اجرا نشده" text="آستانه را انتخاب و Check را اجرا کنید." />}
        </RecordActionScope></div>
        <div className="modal-foot"><span>نمونه‌های کف دست</span><ActionBar><Button variant="ghost" onClick={onClose}>بستن</Button></ActionBar></div>
      <ActionBarOutlet /></ActionBarProvider></section>
    </div>
  );
}

function Events() {
  const { language } = useLanguage();
  const historyDate = useMemo(() => new Intl.DateTimeFormat(language === "fa" ? "fa-IR" : "en-GB", { dateStyle: "short" }), [language]);
  const historyTime = useMemo(() => new Intl.DateTimeFormat(language === "fa" ? "fa-IR" : "en-GB", { timeStyle: "medium" }), [language]);
  type DeleteMode = "all" | "today" | "7days" | "30days" | "custom";
  type DeleteSelection = { range: { fromUtc?: string; toUtc?: string }; label: string };
  const [filter, setFilter] = useState("");
  const [scenario, setScenario] = useState("");
  const [scenarioId, setScenarioId] = useState("");
  const [triggerId, setTriggerId] = useState("");
  const [taskId, setTaskId] = useState("");
  const settings = useSettings();
  const triggers = useTriggers();
  const [searchParams] = useSearchParams();
  const [recordKind, setRecordKind] = useState(() => {
    const kind = searchParams.get("recordKind") ?? "";
    return ["Detection", "Scenario", "Legacy"].includes(kind) ? kind : "";
  });
  const recordKinds = [
    { value: "", label: "همهٔ رکوردها", icon: Archive },
    { value: "Scenario", label: "رکوردهای تریگر", icon: BellRing },
    { value: "Detection", label: "رکوردهای پردازش", icon: Activity },
    { value: "Legacy", label: "سوابق قدیمی", icon: Database },
  ];
  const scopeLabel = recordKinds.find(item => item.value === recordKind)!.label;
  const [deleteMode, setDeleteMode] = useState<DeleteMode>("all");
  const [deleteFrom, setDeleteFrom] = useState("");
  const [deleteTo, setDeleteTo] = useState("");
  const [deleteNotice, setDeleteNotice] = useState("");
  const [deleteError, setDeleteError] = useState("");
  const [pageSize, setPageSize] = useState(50);
  const [page, setPage] = useState(0);
  const deleteEvents = useDeleteEvents();
  const [pendingDelete, setPendingDelete] = useState<{ selection: EventDeletionRequest; message: string }>();
  const historyFilters = { recordKind, scenario, scenarioId, triggerId, taskId };
  const events = useEvents(
    `&${eventHistoryQuery(historyFilters)}`,
    500,
  );
  const scenarioOptions = new Map<string, string>();
  for (const item of events.data ?? []) if (item.scenarioId) scenarioOptions.set(item.scenarioId, item.scenarioName || item.scenarioId);
  for (const profile of settings.data?.service.historySubscription.profiles ?? []) scenarioOptions.set(profile.id, profile.name);
  if (scenarioId && !scenarioOptions.has(scenarioId)) scenarioOptions.set(scenarioId, scenarioId);
  const taskOptions = new Map<string, string>();
  for (const item of events.data ?? []) if (item.recordKind === "Detection" && typeof item.source.taskId === "string" && item.source.taskId) {
    taskOptions.set(item.source.taskId, [s(item.source.cameraName), s(item.source.roiName), s(item.source.taskName, item.source.taskId)].filter(Boolean).join(" / "));
  }
  for (const camera of settings.data?.detection.cameras ?? []) for (const roi of camera.rois) for (const task of roi.processing) {
    taskOptions.set(task.id, `${camera.name} / ${roi.name} / ${task.name || task.type}`);
  }
  if (taskId && !taskOptions.has(taskId)) taskOptions.set(taskId, taskId);
  const triggerOptions = new Map<string, string>();
  for (const item of events.data ?? []) for (const key of ["matchingTriggerIds", "suppressedTriggerIds"]) {
    const ids = item.trigger[key];
    if (Array.isArray(ids)) for (const id of ids) if (typeof id === "string") triggerOptions.set(id, id);
  }
  for (const trigger of triggers.data?.items ?? []) triggerOptions.set(trigger.id, trigger.name);
  if (triggerId && !triggerOptions.has(triggerId)) triggerOptions.set(triggerId, triggerId);
  const resetHistorySelection = () => { setPage(0); setSelected(undefined); setDeleteError(""); setDeleteNotice(""); };
  const getDeleteSelection = (): DeleteSelection | null => {
    const now = new Date();
    if (deleteMode === "all") return { range: {}, label: "همهٔ تاریخچه" };
    if (deleteMode === "today") {
      const from = new Date(now);
      from.setHours(0, 0, 0, 0);
      return { range: { fromUtc: from.toISOString(), toUtc: now.toISOString() }, label: "رخدادهای امروز" };
    }
    if (deleteMode === "7days" || deleteMode === "30days") {
      const days = deleteMode === "7days" ? 7 : 30;
      const from = new Date(now.getTime() - days * 24 * 60 * 60 * 1000);
      return { range: { fromUtc: from.toISOString(), toUtc: now.toISOString() }, label: `رخدادهای ${days} روز اخیر` };
    }
    if (!deleteFrom || !deleteTo) return null;
    const from = new Date(`${deleteFrom}T00:00:00`);
    const to = new Date(`${deleteTo}T23:59:59.999`);
    if (Number.isNaN(from.getTime()) || Number.isNaN(to.getTime()) || from > to) return null;
    return { range: { fromUtc: from.toISOString(), toUtc: to.toISOString() }, label: `رخدادهای ${deleteFrom} تا ${deleteTo}` };
  };

  const [selected, setSelected] = useState<string>();
  const client = useQueryClient();
  const normalizedFilter = filter.trim().toLocaleLowerCase();
  const list = useMemo(() => {
    const source = events.data ?? [];
    if (!normalizedFilter) return source.slice().sort((a, b) => b.sequence - a.sequence);
    return source
      .filter((event) => {
        const face = objectValue(event.components.face);
        const recognition = objectValue(face.recognition);
        const searchText = [
          eventTitle(event),
          event.eventType,
          event.scenario,
          event.scenarioName,
          s(event.source.cameraName),
          s(event.source.cameraId),
          s(event.source.roiName),
          s(event.components.plate?.plateText),
          s(event.components.face?.label),
          s(event.components.palm?.label),
          s(recognition.name),
          s(objectValue(event.components.palm?.recognition).name),
        ].join(" ").toLocaleLowerCase();
        return searchText.includes(normalizedFilter);
      })
      .sort((a, b) => b.sequence - a.sequence);
  }, [events.data, normalizedFilter]);
  const selectEvent = (event: DetectionEvent) => {
    // The list already contains the complete event envelope. Hydrate the
    // detail query so the preview renders immediately; useEvent may refresh
    // it in the background when the cached value becomes stale.
    client.setQueryData(["event", event.eventId], event);
    setSelected(event.eventId);
  };
  const deletePreview = getDeleteSelection();
  const previewList = deleteMode === "all"
    ? list
    : deletePreview?.range.fromUtc && deletePreview.range.toUtc
      ? list.filter((event) => {
          const occurred = new Date(event.occurredAtUtc).getTime();
          return occurred >= new Date(deletePreview.range.fromUtc!).getTime() && occurred <= new Date(deletePreview.range.toUtc!).getTime();
      })
      : [];
  const pageCount = Math.max(1, Math.ceil(previewList.length / pageSize));
  const activePage = Math.min(page, pageCount - 1);
  const pageStart = activePage * pageSize;
  const pageEnd = Math.min(pageStart + pageSize, previewList.length);
  const pagedPreviewList = previewList.slice(pageStart, pageEnd);

  useEffect(() => {
    if (page !== activePage) setPage(activePage);
  }, [activePage, page]);

  const runDelete = () => {
    setDeleteError("");
    setDeleteNotice("");
    const selection = getDeleteSelection();
    if (!selection) {
      setDeleteError(deleteMode === "custom" ? "برای حذف بازهٔ سفارشی، تاریخ شروع و پایان معتبر انتخاب کنید." : "بازهٔ انتخابی معتبر نیست.");
      return;
    }
    if (normalizedFilter) return;
    const cascadeWarning = !recordKind || recordKind === "Detection"
      ? translateText("با حذف پردازش، تمام رکوردهای تریگر وابسته نیز حذف می‌شوند؛ حتی اگر خارج از این بازه باشند.", language)
      : translateText(recordKind === "Legacy" ? "سوابق قدیمی به‌صورت مستقل نگه‌داری و حذف می‌شوند." : "حذف رکورد تریگر، رکوردهای پردازش مرتبط را حذف نمی‌کند.", language);
    const confirmation = language === "fa"
      ? `${scopeLabel} در محدودهٔ «${selection.label}»${scenario ? ` با نوع رخداد ${scenario}` : ""}${scenarioId ? `، سناریو «${scenarioOptions.get(scenarioId)}»` : ""}${triggerId ? `، تریگر «${triggerOptions.get(triggerId)}»` : ""}${taskId ? `، پردازش «${taskOptions.get(taskId)}»` : ""} حذف شوند؟\n${cascadeWarning}\nاین عملیات قابل بازگشت نیست.`
      : `Delete ${translateText(scopeLabel, language)} in “${translateText(selection.label, language)}”${scenario ? ` with event type ${scenario}` : ""}${scenarioId ? `, scenario “${scenarioOptions.get(scenarioId)}”` : ""}${triggerId ? `, trigger “${triggerOptions.get(triggerId)}”` : ""}${taskId ? `, processing task “${taskOptions.get(taskId)}”` : ""}?\n${cascadeWarning}\nThis cannot be undone.`;
    setPendingDelete({ selection: { ...selection.range, ...historyFilters }, message: confirmation });
  };
  const confirmDelete = () => {
    if (!pendingDelete || deleteEvents.isPending) return;
    const selection = pendingDelete.selection;
    setPendingDelete(undefined);
    deleteEvents.mutate(selection, {
      onSuccess: (result) => {
        setSelected(undefined);
        if (result.state === "Failed") setDeleteError(deletionFailureMessage(result, language));
        else setDeleteNotice(language === "fa" ? `${result.state === "Cancelled" ? "حذف لغو شد. " : ""}${result.deletedCount.toLocaleString("fa-IR")} رکورد حذف شد.` : `${result.state === "Cancelled" ? "Deletion cancelled. " : ""}${result.deletedCount} records deleted.`);
      },
      onError: (error) => setDeleteError(error instanceof Error ? error.message : "حذف تاریخچه ناموفق بود."),
    });
  };

  const deleteLabel: Record<DeleteMode, string> = {
    all: "حذف همه",
    today: "حذف امروز",
    "7days": "حذف ۷ روز",
    "30days": "حذف ۳۰ روز",
    custom: "حذف بازه",
  };
  const eventsActions = (
    <div className="page-actions">
      <div className="search-box">
        <Search size={17} />
        <input
          value={filter}
          onChange={(e) => {
            setFilter(e.target.value);
            setPage(0);
          }}
          placeholder="پلاک، نام، دوربین..."
          aria-label="جستجوی تاریخچه"
        />
      </div>
      <select
        className="toolbar-select"
        value={scenario}
        aria-label="نوع تشخیص"
        disabled={deleteEvents.isPending}
        onChange={(e) => {
          setScenario(e.target.value);
          resetHistorySelection();
        }}
      >
        <option value="">همهٔ انواع تشخیص</option>
        <option value="PlateOnly">پلاک</option>
        <option value="FaceRecognition">چهره</option>
        <option value="PalmRecognition">کف دست</option>
        {recordKind !== "Detection" && <>
          <option value="PlateFaceAssociation">پلاک + چهره</option>
          <option value="PlatePalmAssociation">پلاک + کف دست</option>
          <option value="PlateFacePalmAssociation">پلاک + چهره + کف دست</option>
          <option value="FacePalmAssociation">چهره + کف دست</option>
        </>}
      </select>
      {recordKind !== "Detection" && recordKind !== "Legacy" && <>
        <select className="toolbar-select history-identity-filter" aria-label="سناریو" value={scenarioId} disabled={deleteEvents.isPending}
          onChange={(e) => { setScenarioId(e.target.value); if (e.target.value) setRecordKind("Scenario"); resetHistorySelection(); }}>
          <option value="">همهٔ سناریوها</option>
          {[...scenarioOptions].map(([id, name]) => <option key={id} value={id} translate="no">{name}</option>)}
        </select>
        <select className="toolbar-select history-identity-filter" aria-label="تریگر" value={triggerId} disabled={deleteEvents.isPending}
          onChange={(e) => { setTriggerId(e.target.value); if (e.target.value) setRecordKind("Scenario"); resetHistorySelection(); }}>
          <option value="">همهٔ تریگرها</option>
          {[...triggerOptions].map(([id, name]) => <option key={id} value={id} translate="no">{name}</option>)}
        </select>
      </>}
      {recordKind === "Detection" && <select className="toolbar-select history-identity-filter" aria-label="پردازش" value={taskId} disabled={deleteEvents.isPending}
        onChange={(e) => { setTaskId(e.target.value); resetHistorySelection(); }}>
        <option value="">همهٔ پردازش‌ها</option>
        {[...taskOptions].map(([id, name]) => <option key={id} value={id} translate="no">{name}</option>)}
      </select>}
      <div className="event-delete-tools">
        <select
          className="toolbar-select"
          value={deleteMode}
          onChange={(e) => {
            setDeleteMode(e.target.value as DeleteMode);
            setDeleteError("");
            setDeleteNotice("");
            setPage(0);
          }}
          aria-label="بازهٔ تاریخچه"
        >
          <option value="all">همهٔ تاریخچه</option>
          <option value="today">امروز</option>
          <option value="7days">۷ روز اخیر</option>
          <option value="30days">۳۰ روز اخیر</option>
          <option value="custom">بازهٔ سفارشی</option>
        </select>
        {deleteMode === "custom" && (
          <>
            <input className="toolbar-select event-date-input" type="date" value={deleteFrom} onChange={(e) => setDeleteFrom(e.target.value)} aria-label="از تاریخ" />
            <input className="toolbar-select event-date-input" type="date" value={deleteTo} onChange={(e) => setDeleteTo(e.target.value)} aria-label="تا تاریخ" />
          </>
        )}
        <ActionBar><Button variant="danger" icon={Trash2} disabled={deleteEvents.isPending || Boolean(normalizedFilter) || !deletePreview || events.isPending || Boolean(events.error)} onClick={runDelete}>
          {deleteEvents.isPending ? "در حال حذف..." : deleteLabel[deleteMode]}
        </Button></ActionBar>
        {(deleteError || deleteNotice) && <small className={deleteError ? "event-delete-error" : "event-delete-notice"}>{deleteError || deleteNotice}</small>}
      </div>
    </div>
  );
  return (
    <div className="history-page">
      {pendingDelete && <HistoryDeleteDialog message={pendingDelete.message} onConfirm={confirmDelete} onCancel={() => setPendingDelete(undefined)} />}
      {deleteEvents.progress && <HistoryDeletionProgress status={deleteEvents.progress} connectionLost={deleteEvents.connectionLost} onCancel={deleteEvents.cancel} onClose={deleteEvents.closeProgress} />}
      <header className="history-page-head">
        <h1>تاریخچهٔ تشخیص</h1>
      </header>
      <div className="history-kind-tabs" role="group" aria-label="نوع رکوردهای تاریخچه">
        {recordKinds.map(({ value, label, icon: Icon }) => (
          <button type="button" key={value} aria-pressed={recordKind === value} disabled={deleteEvents.isPending} onClick={() => {
            setRecordKind(value); setScenario(""); setScenarioId(""); setTriggerId(""); setTaskId(""); resetHistorySelection();
          }}><Icon size={15} />{label}</button>
        ))}
      </div>
      <div className="events-layout">
        {selected && (
          <section className="event-side event-preview-top">
            <EventPreview id={selected} onClose={() => setSelected(undefined)} onDeleted={(count) => {
              setSelected(undefined);
              setDeleteNotice(language === "fa" ? `${count.toLocaleString("fa-IR")} رکورد، با احتساب وابستگی‌ها، حذف شد.` : `${count} records deleted, including dependent records.`);
            }} />
          </section>
        )}
        <section className="panel events-panel">
          <div className="panel-head compact">
            <div className="history-grid-heading">
              <h3>{scopeLabel}</h3>
              <span className="history-record-count" translate="no">{language === "fa" ? `${previewList.length.toLocaleString("fa-IR")} رکورد` : `${previewList.length} records`}</span>
              <Button
                variant="soft"
                icon={RefreshCw}
                disabled={events.isFetching}
                onClick={() => void events.refetch()}
              >
                تازه‌سازی
              </Button>
            </div>
            <div className="events-panel-head-actions">{eventsActions}</div>
          </div>
          <div aria-busy={events.isFetching}>
            <DataTable<DetectionEvent[]> className="app-grid" value={pagedPreviewList} dataKey="eventId" size="small" showGridlines rowHover
              tableStyle={{ minWidth: '1000px' }} aria-label={translateText("تاریخچهٔ تشخیص", language)}
              selectionMode="single" selection={pagedPreviewList.find(event => event.eventId === selected) ?? null}
              metaKeySelection={false} onSelectionChange={event => { if (event.value) selectEvent(event.value); }}
              emptyMessage={translateText(events.isPending ? "در حال دریافت رخدادها…" : "رخدادی وجود ندارد", language)}>
              <Column header={translateText("رخداد", language)} body={(event: DetectionEvent) => {
              const summaries = detectionSummaries(event).map(item => ({ ...item,
                value: item.value === item.label || item.value === `${item.label} ناشناس` ? translateText(item.value, language) : item.value,
              }));
              const combined = summaries.length > 1;
              const KindIcon = combined ? Zap : summaries[0]?.kind === "face" ? UserRound : summaries[0]?.kind === "palm" ? Hand : summaries[0]?.kind === "plate" ? ScanLine : Archive;
              const title = combined ? event.scenarioName || translateText(eventTitle(event), language) : summaries[0]?.value || translateText(eventTitle(event), language);
              const context = s(event.source.taskName, event.scenarioName || translateText(summaries[0]?.label || event.scenario, language));
              return (
                <span className="grid-inline">
                  <button type="button" className="grid-link" onClick={() => selectEvent(event)} aria-pressed={selected === event.eventId}>
                    <KindIcon size={14} aria-hidden="true" />
                    <bdi className="grid-summary" translate="no" dir={!combined && summaries[0]?.kind === "plate" ? "ltr" : "auto"}>{title}</bdi>
                    <span className="grid-muted" translate="no" dir="ltr">#{event.sequence}</span>
                  </button>
                  <span className="grid-muted grid-summary" translate="no">{combined ? summaries.map((item, index) => <React.Fragment key={item.kind}>{index > 0 && " · "}<bdi dir={item.kind === "plate" ? "ltr" : "auto"}>{item.value}</bdi></React.Fragment>) : <bdi>{context}</bdi>}</span>
                </span>);
              }} />
              <Column header={translateText("دوربین / ROI", language)} body={(event: DetectionEvent) =>
                <span className="grid-inline" translate="no"><bdi>{s(event.source.cameraName, s(event.source.cameraId, "—"))}</bdi>
                  <bdi className="grid-muted">{s(event.source.roiName, "—")}</bdi></span>} />
              <Column header={translateText("نوع رکورد / اعلان", language)} body={(event: DetectionEvent) =>
                <span className="grid-inline">
                  <EventRecordBadge kind={event.recordKind} />
                  {event.recordKind === "Scenario" && <span className={event.trigger.matched ? "history-notification-matched" : "grid-muted"}>
                    {translateText(event.trigger.matched ? "اعلان منطبق" : "ثبت‌شده", language)}</span>}
                </span>} />
              <Column header={translateText("زمان", language)} body={(event: DetectionEvent) => {
                const occurred = new Date(event.occurredAtUtc);
                return Number.isNaN(occurred.getTime()) ? "—" : <time dateTime={event.occurredAtUtc} translate="no">
                  <bdi>{historyDate.format(occurred)} · {historyTime.format(occurred)}</bdi></time>;
              }} />
            </DataTable>
            {events.isPending ? <Loading /> : events.error ? <ErrorBox message={events.error.message} /> : !previewList.length && (
              <Empty
                icon={Activity}
                title={deleteMode === "all" ? "رخدادی وجود ندارد" : "در این بازه رخدادی وجود ندارد"}
              />
            )}
          </div>
          {previewList.length > 0 && (
            <div className="event-pagination" aria-label="صفحه‌بندی رخدادها">
              <Button
                variant="ghost"
                icon={language === "fa" ? ChevronRight : ChevronLeft}
                disabled={activePage === 0}
                onClick={() => setPage((current) => Math.max(0, current - 1))}
              >
                قبلی
              </Button>
              <span translate="no">
                {language === "fa" ? `${(pageStart + 1).toLocaleString("fa-IR")}–${pageEnd.toLocaleString("fa-IR")} از ${previewList.length.toLocaleString("fa-IR")} · صفحهٔ ${(activePage + 1).toLocaleString("fa-IR")} از ${pageCount.toLocaleString("fa-IR")}` : `${pageStart + 1}–${pageEnd} of ${previewList.length} · Page ${activePage + 1} of ${pageCount}`}
              </span>
              <label className="event-page-size">
                <span>تعداد</span>
                <select
                  className="toolbar-select"
                  value={pageSize}
                  onChange={(e) => {
                    setPageSize(Number(e.target.value));
                    setPage(0);
                  }}
                  aria-label="تعداد رخداد در صفحه"
                >
                  <option value={50}>۵۰</option>
                  <option value={100}>۱۰۰</option>
                  <option value={200}>۲۰۰</option>
                </select>
              </label>
              <Button
                variant="ghost"
                icon={language === "fa" ? ChevronLeft : ChevronRight}
                disabled={activePage >= pageCount - 1}
                onClick={() => setPage((current) => Math.min(pageCount - 1, current + 1))}
              >
                بعدی
              </Button>
            </div>
          )}
        </section>
      </div>
    </div>
  );
}
function EventRecordBadge({ kind }: { kind: DetectionEvent["recordKind"] }) {
  const { language } = useLanguage();
  return <span translate="no" className={`history-record-kind ${kind === "Scenario" ? "scenario" : kind === "Detection" ? "processing" : "legacy"}`}>
    {kind === "Scenario" ? <BellRing size={14} /> : kind === "Detection" ? <Activity size={14} /> : <Database size={14} />}
    {translateText(kind === "Scenario" ? "تریگر" : kind === "Detection" ? "پردازش" : "سابقهٔ قدیمی", language)}
  </span>;
}
function EventPreview({ id, onDeleted, onClose }: { id: string; onDeleted?: (count: number) => void; onClose?: () => void }) {
  const event = useEvent(id);
  const [payloadOpen, setPayloadOpen] = useState(false);
  const deletion = useDeleteEvents();
  const [pendingDelete, setPendingDelete] = useState<{ eventId: string; message: string }>();
  const navigate = useNavigate();
  const { language } = useLanguage();
  const progressDialog = deletion.progress && <HistoryDeletionProgress status={deletion.progress} connectionLost={deletion.connectionLost} onCancel={deletion.cancel} onClose={() => {
    const result = deletion.progress!;
    deletion.closeProgress();
    if (result.deletedCount > 0 || result.state === "Completed") {
      if (onDeleted) onDeleted(result.deletedCount);
      else navigate("/events");
    }
  }} />;
  if (progressDialog) return progressDialog;
  if (event.isLoading)
    return (
      <div className="panel">
        <Loading />
      </div>
    );
  if (!event.data) return <ErrorBox />;
  const item = event.data;
  const details = eventDetailRows(item);
  const removeRecord = () => {
    const cascade = item.recordKind === "Detection" ? translateText("با حذف پردازش، تمام رکوردهای تریگر وابسته نیز حذف می‌شوند؛ حتی اگر خارج از این بازه باشند.", language) : "";
    const question = language === "fa" ? `رکورد #${item.sequence} حذف شود؟\n${cascade}\nاین عملیات قابل بازگشت نیست.` : `Delete record #${item.sequence}?\n${cascade}\nThis cannot be undone.`;
    setPendingDelete({ eventId: item.eventId, message: question });
  };
  const confirmDelete = () => {
    if (!pendingDelete || deletion.isPending) return;
    const eventId = pendingDelete.eventId;
    setPendingDelete(undefined);
    deletion.mutate({ eventId });
  };
  return (
    <div className="panel event-preview">
      {pendingDelete && <HistoryDeleteDialog message={pendingDelete.message} onConfirm={confirmDelete} onCancel={() => setPendingDelete(undefined)} />}
      {deletion.error && <div className="history-delete-error" role="alert">{deletion.error.message}</div>}
      {onClose && <div className="history-preview-heading"><span>جزئیات رخداد <b translate="no">#{item.sequence}</b></span><Button variant="ghost" icon={X} onClick={onClose}>بستن</Button></div>}
      <div className="event-record-meta">
        <span><b>دوربین</b>{s(item.source.cameraName, s(item.source.cameraId, "—"))}</span>
        <span><b>ROI</b>{s(item.source.roiName, "—")}</span>
        <span><b>زمان</b>{fmtDate(item.occurredAtUtc)}</span>
        {details.map((detail) => (
          <span key={`${detail.kind}:${detail.label}`}>
            <b>{detail.label}</b>
            {detail.value}
            <small>conf: {detail.confidence}</small>
          </span>
        ))}
        <span><b>Sequence</b>#{item.sequence}</span>
        {typeof item.source.sightingCount === "number" && <span><b>تعداد مشاهده</b>{item.source.sightingCount}</span>}
        {typeof item.source.lastSeenAtUtc === "string" && <span><b>آخرین مشاهده</b>{fmtDate(item.source.lastSeenAtUtc)}</span>}
        <span><b>نوع رکورد</b><EventRecordBadge kind={item.recordKind} /></span>
        {item.scenarioName && <span><b>سناریو</b>{item.scenarioName}</span>}
        {Object.entries(item.detectionIds ?? {}).map(([kind, detectionId]) => (
          <span key={kind}><b>{kind === "plate" ? "رفرنس پلاک" : kind === "face" ? "رفرنس چهره" : "رفرنس کف دست"}</b><Link to={`/events/${detectionId}`}>#{detectionId} · مشاهدهٔ تشخیص</Link></span>
        ))}
        {item.source.notificationSuppressed === true && <span><b>اعلان</b>ارسال‌نشده</span>}
        <span><b>Trigger</b>{item.recordKind === "Detection" ? "فقط ثبت تشخیص" : Boolean(item.trigger.matched) ? "matched" : "stored"}</span>
        <div className="event-record-meta-actions">
          <ActionBar><Button variant="danger" icon={Trash2} disabled={deletion.isPending} onClick={removeRecord}>
            {deletion.isPending ? "در حال حذف..." : "حذف این رکورد"}
          </Button></ActionBar>
          <Button
            variant="soft"
            icon={FileJson}
            aria-expanded={payloadOpen}
            onClick={() => setPayloadOpen((open) => !open)}
          >
            {payloadOpen ? "بستن payload" : "نمایش payload"}
          </Button>
        </div>
      </div>
      <div className="artifact-grid">
        {item.artifacts.filter((artifact) => artifact.type.toLocaleLowerCase() !== "roiraw").map((artifact) => (
          <a
            className="artifact"
            key={artifact.artifactId}
            href={serviceUrl(artifact.downloadUrl)}
            target="_blank"
          >
            <img src={serviceUrl(artifact.downloadUrl)} alt={artifact.type} />
            <span>
              {artifact.type} · {Math.round(artifact.sizeBytes / 1024)} KB
            </span>
          </a>
        ))}
      </div>
      {payloadOpen && (
        <div className="json-block">
          <div className="json-title">
            <FileJson size={15} /> payload کامل تریگر و components
          </div>
          <pre>{JSON.stringify(item, null, 2)}</pre>
        </div>
      )}
    </div>
  );
}
function EventDetail() {
  const { eventId } = useParams();
  return (
    <>
      <PageHead
        title="جزئیات رخداد"
      />
      <EventPreview id={eventId ?? ""} />
    </>
  );
}

function Triggers() {
  const query = useTriggers();
  const settings = useSettings();
  const cameras = useCameras();
  const people = usePeople();
  const palmPeople = usePalmPeople();
  const mutation = useTriggerMutation();
  const client = useQueryClient();
  const [selected, setSelected] = useState<TriggerDefinition>();
  const [view, setView] = useState<"triggers" | "scenarios">("triggers");
  const triggerTab = useRef<HTMLButtonElement>(null);
  const scenarioTab = useRef<HTMLButtonElement>(null);
  const changeTabWithKeyboard = (event: React.KeyboardEvent<HTMLButtonElement>) => {
    if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
    event.preventDefault();
    const next = event.key === "Home" ? "triggers" : event.key === "End" ? "scenarios" : view === "triggers" ? "scenarios" : "triggers";
    setView(next);
    (next === "triggers" ? triggerTab : scenarioTab).current?.focus();
  };
  const [search, setSearch] = useState("");
  const activeTrigger = selected ?? query.data?.items[0];
  const filteredTriggers = (query.data?.items ?? []).filter((trigger) =>
    trigger.name.toLocaleLowerCase().includes(search.trim().toLocaleLowerCase()),
  );
  const blank = (): TriggerDefinition => ({
    id: newId(),
    name: "تریگر جدید",
    enabled: true,
    cameraIds: [],
    taskIds: [],
    kinds: [],
    scenarioIds: [],
    includeFace: true, includePlate: true, includePalm: true, includeArtifacts: true,
    cooldownSeconds: 0,
    actions: [{ type: "LiveEvent", enabled: true }],
  });
  const remove = useMutation({
    mutationFn: api.deleteTrigger,
    onSuccess: () => {
      setSelected(undefined);
      void client.invalidateQueries({ queryKey: keys.triggers });
    },
  });
  return (
    <div className="triggers-page">
      <header className="trigger-toolbar">
        <div className="trigger-tabs" role="tablist" aria-label="تریگرها و کلاینت‌ها">
          <button ref={triggerTab} id="triggers-tab" type="button" role="tab" aria-selected={view === "triggers"} aria-controls="triggers-panel"
            tabIndex={view === "triggers" ? 0 : -1} onKeyDown={changeTabWithKeyboard} onClick={() => setView("triggers")}>
            <BellRing size={16} /><span>تریگرها</span><span className="trigger-count">{query.data?.items.length ?? 0}</span>
          </button>
          <button ref={scenarioTab} id="scenarios-tab" type="button" role="tab" aria-selected={view === "scenarios"} aria-controls="scenarios-panel"
            tabIndex={view === "scenarios" ? 0 : -1} onKeyDown={changeTabWithKeyboard} onClick={() => setView("scenarios")}>
            <Radio size={16} /><span>سناریوها</span><span className="trigger-count">{settings.data?.service.historySubscription.profiles.length ?? 0}</span>
          </button>
        </div>
        {view === "triggers" && (
          <ActionBar><Button icon={Plus} onClick={() => { mutation.reset(); setSelected(blank()); }}>
            تریگر جدید
          </Button></ActionBar>
        )}
      </header>
      <div id="scenarios-panel" role="tabpanel" aria-labelledby="scenarios-tab" hidden={view !== "scenarios"}>
        <ActionVisibility active={view === "scenarios"}><HistorySubscriptionEditor cameras={(cameras.data ?? []).filter((camera) => camera.enabled !== false)} /></ActionVisibility>
      </div>
      <div id="triggers-panel" role="tabpanel" aria-labelledby="triggers-tab" hidden={view !== "triggers"}>
      {(query.error || mutation.error || remove.error) && <ErrorBox message={(query.error ?? mutation.error ?? remove.error)?.message} />}
      {mutation.isSuccess && <div className="trigger-notice" role="status"><CheckCircle2 size={18} />تریگر ذخیره شد.</div>}
      <div className="triggers-layout">
        <section className="panel trigger-list">
          <div className="panel-head compact">
            <div>
              <h3>فهرست تریگرها</h3>
            </div>
          </div>
          <label className="trigger-search">
            <Search size={15} />
            <input aria-label="جست‌وجوی تریگر" placeholder="جست‌وجوی تریگر..." value={search} onChange={(event) => setSearch(event.target.value)} />
          </label>
          <div className="trigger-list-items">
          {filteredTriggers.map((trigger) => (
            <button
              type="button"
              className={`trigger-row ${activeTrigger?.id === trigger.id ? "selected" : ""}`}
              aria-pressed={activeTrigger?.id === trigger.id}
              key={trigger.id}
              onClick={() => { mutation.reset(); setSelected(clone(trigger)); }}
            >
              <div className={`trigger-icon ${trigger.enabled ? "on" : ""}`}>
                <BellRing size={17} />
              </div>
              <div>
                <b translate="no">{trigger.name}</b>
                <span>
                  {trigger.enabled ? "فعال" : "غیرفعال"}
                  <span aria-hidden="true"> · </span>
                  {trigger.cooldownSeconds === 0 ? "بدون محدودیت تکرار" : <><span>فاصلهٔ اعلان:</span> {trigger.cooldownSeconds} <span>ثانیه</span></>}
                </span>
              </div>
              <span
                className={`status-dot ${trigger.enabled ? "online" : "muted"}`}
              />
            </button>
          ))}
          </div>
          {query.isPending ? <Loading /> : !filteredTriggers.length && (
            <Empty
              icon={BellRing}
              title={search ? "تریگری پیدا نشد" : "تریگری تعریف نشده"}
              text={search ? "عبارت جست‌وجو را تغییر دهید." : undefined}
            />
          )}
        </section>
        <section className="trigger-editor">
          {activeTrigger ? (
            <ActionVisibility active={view === "triggers"}><TriggerEditor
              trigger={activeTrigger}
              cameras={cameras.data ?? []}
              people={people.data ?? []}
              palmPeople={palmPeople.data ?? []}
              scenarios={settings.data?.service.historySubscription.profiles ?? []}
              busy={mutation.isPending || remove.isPending}
              exists={
                query.data?.items.some((item) => item.id === activeTrigger.id) ??
                false
              }
              onSave={(trigger) =>
                mutation.mutate({
                  mode: query.data?.items.some((item) => item.id === trigger.id)
                    ? "update"
                    : "create",
                  trigger,
                })
              }
              onDelete={() => remove.mutate(activeTrigger.id)}
            /></ActionVisibility>
          ) : (
            <div className="panel editor-placeholder">
              <BellRing size={35} />
              <b>یک تریگر را انتخاب کنید</b>
            </div>
          )}
        </section>
      </div>
      </div>
    </div>
  );
}

function TriggerField({ label, hint, children }: { label: string; hint?: string; children: React.ReactNode }) {
  return <label className="field"><span>{label}</span>{children}{hint && <small className="trigger-field-help">{hint}</small>}</label>;
}

function TriggerOption({ label, hint, checked, onChange }: {
  label: string; hint?: string; checked: boolean; onChange: (checked: boolean) => void;
}) {
  return (
    <label className="trigger-option">
      <input type="checkbox" checked={checked} onChange={(event) => onChange(event.target.checked)} />
      <span><b>{label}</b>{hint && <small>{hint}</small>}</span>
    </label>
  );
}

function HistorySubscriptionEditor({ cameras }: { cameras: CameraStatus[] }) {
  const confirmDelete = useConfirmDelete();
  const settings = useSettings();
  const client = useQueryClient();
  const [draft, setDraft] = useState<ClientSubscription>({ profiles: [] });
  const [activeProfileId, setActiveProfileId] = useState<string>();
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState("");
  const [saved, setSaved] = useState(false);
  const defaultProfile = (): ClientSubscriptionProfile => ({
    id: newId(), name: "سناریوی جدید", mode: "All", cameraIds: [], roiIds: [],
      faceRequired: false, plateRequired: true, palmRequired: false,
    includeFace: true, includePlate: true, includePalm: true,
    includeUnknownFace: true, includeUnknownPalm: true, includeArtifacts: true,
    windowMs: 1500, cooldownSeconds: 0,
  });
  useEffect(() => {
    const source = settings.data?.service.historySubscription;
    if (source) setDraft(clone(source));
  }, [settings.data?.revision]);
  useEffect(() => {
    if (!draft.profiles.some((profile) => profile.id === activeProfileId)) {
      setActiveProfileId(draft.profiles[0]?.id);
    }
  }, [draft.profiles, activeProfileId]);
  const updateProfile = (id: string, patch: Partial<ClientSubscriptionProfile>) =>
    setDraft((current) => ({ profiles: current.profiles.map((profile) => profile.id === id ? { ...profile, ...patch } : profile) }));
  const addProfile = () => {
    const profile = defaultProfile();
    profile.name = `سناریو ${draft.profiles.length + 1}`;
    setDraft((current) => ({ profiles: [...current.profiles, profile] }));
    setActiveProfileId(profile.id);
  };
  const removeProfile = (id: string) => setDraft((current) => ({ profiles: current.profiles.filter((profile) => profile.id !== id) }));
  const toggleCamera = (profile: ClientSubscriptionProfile, cameraId: string) => updateProfile(profile.id, {
    cameraIds: profile.cameraIds.includes(cameraId) ? profile.cameraIds.filter((item) => item !== cameraId) : [...profile.cameraIds, cameraId],
  });
  const save = async () => {
    if (!settings.data) return;
    setSaving(true);
    setSaveError("");
    setSaved(false);
    try {
      await api.saveSettings({
        revision: settings.data.revision,
        service: { ...settings.data.service, historySubscription: draft },
      });
      await client.invalidateQueries({ queryKey: keys.settings });
      setSaved(true);
    } catch (error) {
      setSaveError(error instanceof Error ? error.message : "ذخیره سناریوها ناموفق بود.");
    } finally {
      setSaving(false);
    }
  };
  const activeId = activeProfileId ?? draft.profiles[0]?.id;
  const cameraTitle = (profile: ClientSubscriptionProfile) => {
    const names = profile.cameraIds.map((id) => cameras.find((camera) => camera.id === id)?.name ?? id).filter(Boolean);
    return names.length ? names.join("، ") : "همهٔ دوربین‌ها";
  };
  return (
    <section className="panel client-subscription-panel">
      <div className="panel-head trigger-section-head">
        <div>
          <h3>سناریوها</h3>
        </div>
        <ActionBar>
          <Button variant="soft" icon={Plus} onClick={addProfile}>سناریوی جدید</Button>
          <Button icon={Save} onClick={() => void save()} disabled={saving || !settings.data}>{saving ? "در حال ذخیره..." : "ذخیره سناریوها"}</Button>
        </ActionBar>
      </div>
      {(settings.error || saveError) && <ErrorBox message={saveError || settings.error?.message} />}
      {saved && <div className="trigger-notice" role="status"><CheckCircle2 size={18} />سناریوها ذخیره شدند.</div>}
      <div className="scenario-workspace">
      {draft.profiles.length > 0 && (
        <div className="scenario-list" role="group" aria-label="انتخاب سناریو">
          {draft.profiles.map((profile) => (
            <button type="button" className={`scenario-list-item ${profile.id === activeId ? "active" : ""}`} key={profile.id} aria-pressed={profile.id === activeId} onClick={() => setActiveProfileId(profile.id)}>
              <Radio size={16} />
              <span><b translate="no">{profile.name}</b><small translate="no">{cameraTitle(profile)}</small></span>
            </button>
          ))}
        </div>
      )}
      <div className="subscription-profiles">
        {draft.profiles.filter((profile) => profile.id === activeId).map((profile) => (
          <div className="subscription-profile" key={profile.id}>
            <div className="subscription-profile-head">
              <div><h3 translate="no">{profile.name}</h3></div>
              <ActionBar><Button variant="danger" icon={Trash2} onClick={async () => { if (await confirmDelete(`سناریو «${profile.name}» حذف شود؟`)) removeProfile(profile.id); }}>حذف سناریو</Button></ActionBar>
            </div>
            <section className="trigger-section">
              <h4>مشخصات و زمان‌بندی</h4>
              <div className="form-grid">
              <TriggerField label="نام سناریو"><input value={profile.name} onChange={(e) => updateProfile(profile.id, { name: e.target.value })} /></TriggerField>
              <TriggerField label="شرط پایهٔ سناریو" >
                <select value={profile.mode} onChange={(e) => updateProfile(profile.id, { mode: e.target.value as ClientSubscriptionProfile["mode"] })}>
                  <option value="All">هر تشخیص معتبر</option><option value="Plate">وجود پلاک</option><option value="Palm">وجود کف دست</option><option value="KnownFace">چهرهٔ شناخته‌شده</option><option value="KnownPalm">کف دست شناخته‌شده</option>
                </select>
              </TriggerField>
              <TriggerField label="بازهٔ ارتباط تشخیص‌ها (میلی‌ثانیه)" hint="۰ یعنی فقط یک تصویر"><input type="number" min="0" max="10000" step="100" value={profile.windowMs} onChange={(e) => updateProfile(profile.id, { windowMs: Number(e.target.value) })} /></TriggerField>
              <TriggerField label="فاصلهٔ تکرار سناریو (ثانیه)" hint="۰ یعنی بدون محدودیت"><input type="number" min="0" max="3600" value={profile.cooldownSeconds} onChange={(e) => updateProfile(profile.id, { cooldownSeconds: Number(e.target.value) })} /></TriggerField>
              </div>
            </section>
            <section className="trigger-section">
              <h4>تشخیص‌های الزامی</h4>
              <div className="trigger-options three-columns">
                <TriggerOption label="چهره" checked={profile.faceRequired || profile.mode === "KnownFace"} onChange={(value) => updateProfile(profile.id, { faceRequired: value, ...(value === false && profile.mode === "KnownFace" ? { mode: "All" } : {}) })} />
                <TriggerOption label="پلاک" checked={profile.plateRequired || profile.mode === "Plate"} onChange={(value) => updateProfile(profile.id, { plateRequired: value, ...(value === false && profile.mode === "Plate" ? { mode: "All" } : {}) })} />
                <TriggerOption label="کف دست" checked={profile.palmRequired || profile.mode === "Palm" || profile.mode === "KnownPalm"} onChange={(value) => updateProfile(profile.id, { palmRequired: value, ...(value === false && (profile.mode === "Palm" || profile.mode === "KnownPalm") ? { mode: "All" } : {}) })} />
              </div>
              <div className="trigger-options">
                <TriggerOption label="پذیرش چهرهٔ ناشناس" checked={profile.includeUnknownFace} onChange={(value) => updateProfile(profile.id, { includeUnknownFace: value })} />
                <TriggerOption label="پذیرش کف دست ناشناس" checked={profile.includeUnknownPalm} onChange={(value) => updateProfile(profile.id, { includeUnknownPalm: value })} />
              </div>
            </section>
            <section className="trigger-section">
              <h4>اطلاعات تکمیلی رخداد</h4>
              <div className="trigger-options">
                <TriggerOption label="چهرهٔ تکمیلی" checked={profile.includeFace} onChange={(value) => updateProfile(profile.id, { includeFace: value })} />
                <TriggerOption label="پلاک تکمیلی" checked={profile.includePlate} onChange={(value) => updateProfile(profile.id, { includePlate: value })} />
                <TriggerOption label="کف دست تکمیلی" checked={profile.includePalm} onChange={(value) => updateProfile(profile.id, { includePalm: value })} />
                <TriggerOption label="تصاویر تشخیص‌ها" checked={profile.includeArtifacts} onChange={(value) => updateProfile(profile.id, { includeArtifacts: value })} />
              </div>
            </section>
            <section className="trigger-section">
              <h4>محدودهٔ سناریو</h4>
              <div className="trigger-scope">
                <b>دوربین‌های این سناریو</b>
                <small>خالی یعنی همهٔ دوربین‌ها</small>
                <div>{cameras.map((camera) => <label key={camera.id} className="scope-chip"><input type="checkbox" checked={profile.cameraIds.includes(camera.id)} onChange={() => toggleCamera(profile, camera.id)} /><span translate="no">{camera.name}</span></label>)}</div>
                {!cameras.length && <p>دوربین فعالی وجود ندارد.</p>}
              </div>
              <TriggerField label="شناسهٔ ناحیه‌ها (ROI)" hint="شناسه‌ها را با کاما جدا کنید. خالی یعنی همهٔ ناحیه‌ها."><input dir="ltr" value={profile.roiIds.join(", ")} onChange={(e) => updateProfile(profile.id, { roiIds: e.target.value.split(",").map((item) => item.trim()).filter(Boolean) })} placeholder="roi-1, roi-2" /></TriggerField>
            </section>
          </div>
        ))}
        {!draft.profiles.length && <Empty icon={Radio} title="سناریویی تعریف نشده"  />}
      </div>
      </div>
    </section>
  );
}
function TriggerEditor({
  trigger,
  cameras,
  people,
  palmPeople,
  scenarios,
  busy,
  exists,
  onSave,
  onDelete,
}: {
  trigger: TriggerDefinition;
  cameras: CameraStatus[];
  people: FaceIdentity[];
  palmPeople: PalmIdentity[];
  scenarios: ClientSubscriptionProfile[];
  busy: boolean;
  exists: boolean;
  onSave: (trigger: TriggerDefinition) => void;
  onDelete: () => void;
}) {
  const confirmDelete = useConfirmDelete();
  const [draft, setDraft] = useState(trigger);
  useEffect(() => setDraft(trigger), [trigger]);
  const [testBusy, setTestBusy] = useState(false);
  const [testResult, setTestResult] = useState<TriggerTestEvaluationResult>();
  const [copyNotice, setCopyNotice] = useState(false);
  useEffect(() => {
    setTestResult(undefined);
    setCopyNotice(false);
  }, [trigger.id]);
  const update = (key: keyof TriggerDefinition, value: unknown) =>
    setDraft({ ...draft, [key]: value });
  const copyTriggerId = async () => {
    try {
      await navigator.clipboard.writeText(draft.id);
      setCopyNotice(true);
      window.setTimeout(() => setCopyNotice(false), 1800);
    } catch {
      setCopyNotice(false);
    }
  };
  const testTrigger = async () => {
    if (testBusy) return;
    setTestBusy(true);
    setTestResult(undefined);
    try {
      const response = await api.testTrigger(draft.id, draft);
      setTestResult(response.result);
    } catch (error) {
      setTestResult({
        matched: false,
        reason: error instanceof Error ? error.message : "خطا در اجرای تست Trigger",
        eventId: "",
        sequence: 0,
        eventType: "—",
        scenario: "—",
        cameraId: "—",
        failedChecks: [],
      });
    } finally {
      setTestBusy(false);
    }
  };
  const toggleCamera = (id: string) =>
    update(
      "cameraIds",
      draft.cameraIds.includes(id)
        ? draft.cameraIds.filter((item) => item !== id)
        : [...draft.cameraIds, id],
    );
  return (
    <section className="panel trigger-form">
      <div className="panel-head trigger-section-head">
        <div>
          <h3>تنظیم تریگر</h3>
          <span>{exists ? "ویرایش تعریف موجود" : "تعریف جدید"}</span>
        </div>
        <TriggerOption label="تریگر فعال باشد"
          checked={draft.enabled}
          onChange={(value) => update("enabled", value)}
        />
      </div>
      <section className="trigger-section">
      <h4>مشخصات و اعلان</h4>
      <div className="form-grid">
        <TriggerField label="نام تریگر">
          <input
            value={draft.name}
            onChange={(e) => update("name", e.target.value)}
          />
        </TriggerField>
        <TriggerField label="فاصلهٔ اعلان تریگر (ثانیه)" hint="۰ یعنی بدون محدودیت">
          <input type="number" min="0" value={draft.cooldownSeconds} onChange={(e) => update("cooldownSeconds", Number(e.target.value))} />
        </TriggerField>
      </div>
      </section>
      <section className="trigger-section">
        <h4>رخدادهای موردنیاز</h4>
        <div className="trigger-scope-grid">
        <div className="trigger-scope">
          <b>سناریوهای موردنیاز کلاینت</b>
          <small>انتخاب خالی یعنی دریافت همهٔ سناریوهای کامل.</small>
          <div>{scenarios.map((scenario) => <label key={scenario.id} className="scope-chip"><input type="checkbox" checked={(draft.scenarioIds ?? []).includes(scenario.id)} onChange={() => update("scenarioIds", (draft.scenarioIds ?? []).includes(scenario.id) ? (draft.scenarioIds ?? []).filter(id => id !== scenario.id) : [...(draft.scenarioIds ?? []), scenario.id])} /><span translate="no">{scenario.name}</span></label>)}</div>
          {!scenarios.length && <p>سناریویی تعریف نشده</p>}
        </div>
        <div className="trigger-scope">
          <b>محدودکردن به دوربین‌ها</b>
          <small>خالی‌بودن یعنی همهٔ دوربین‌ها</small>
          <div>{cameras.map((camera) => <label key={camera.id} className="scope-chip"><input type="checkbox" checked={draft.cameraIds.includes(camera.id)} onChange={() => toggleCamera(camera.id)} /><span translate="no">{camera.name}</span></label>)}</div>
          {!cameras.length && <p>دوربینی تعریف نشده است.</p>}
        </div>
        </div>
      </section>
      <section className="trigger-section">
        <h4>محتوای اعلان</h4>
        <div className="trigger-options trigger-payload-options">{([['includePlate', 'اطلاعات پلاک'], ['includeFace', 'اطلاعات چهره'], ['includePalm', 'اطلاعات کف دست'], ['includeArtifacts', 'تصاویر']] as const).map(([key, label]) => <TriggerOption key={key} label={label} checked={draft[key] !== false} onChange={value => update(key, value)} />)}</div>
      </section>
      <details className="trigger-section trigger-advanced" key={`filters-${trigger.id}`}>
        <summary><span><b>فیلترهای تکمیلی</b></span><span className="trigger-detail-state">{draft.kinds.length > 0 || draft.labelEquals || draft.plateTextEquals || draft.minimumConfidence != null || draft.identityId ? "دارای فیلتر" : "اختیاری"}</span><ChevronDown size={18} /></summary>
        <div className="form-grid">
        <TriggerField label="فیلتر تکمیلی نوع تشخیص">
          <select
            value={draft.kinds[0] ?? ""}
            onChange={(e) => update("kinds", e.target.value ? [e.target.value] : [])}
          >
            <option value="">همهٔ انواع سناریو</option>
            <option value="PlateRecognition">تشخیص پلاک</option>
            <option value="FaceRecognition">تشخیص چهره</option>
            <option value="PlateFaceMatch">پلاک و چهره</option>
            <option value="PalmRecognition">تشخیص کف دست</option>
            <option value="PalmUnknown">کف دست ناشناس</option>
            <option value="PlatePalmMatch">پلاک و کف دست</option>
          </select>
        </TriggerField>
        <TriggerField label="برچسب تشخیص" hint="تطبیق دقیق با برچسب">
          <input
            value={draft.labelEquals ?? ""}
            onChange={(e) => update("labelEquals", e.target.value || undefined)}
            placeholder="اختیاری"
          />
        </TriggerField>
        <TriggerField label="متن پلاک" hint="تطبیق دقیق با متن پلاک">
          <input
            value={draft.plateTextEquals ?? ""}
            onChange={(e) =>
              update("plateTextEquals", e.target.value || undefined)
            }
            placeholder="اختیاری"
          />
        </TriggerField>
        <TriggerField label="حداقل اطمینان" hint="عددی بین ۰ و ۱؛ خالی یعنی بدون فیلتر">
          <input
            type="number"
            min="0"
            max="1"
            step=".01"
            value={draft.minimumConfidence ?? ""}
            onChange={(e) =>
              update(
                "minimumConfidence",
                e.target.value ? Number(e.target.value) : undefined,
              )
            }
          />
        </TriggerField>
        <TriggerField label="هویت چهره یا کف دست">
          <select
            value={draft.identityId ?? ""}
            onChange={(e) => update("identityId", e.target.value || undefined)}
          >
            <option value="">همهٔ افراد</option>
            {people
              .filter((item) => !item.isUnknown)
              .map((person) => (
                <option key={person.id} value={person.id} translate="no">
                  #{person.personNumber} {person.name}
                </option>
              ))}
            {palmPeople
              .filter((item) => item.samples.length > 0 && !item.isUnknown)
              .map((person) => (
                <option key={`palm-${person.id}`} value={person.id} translate="no">
                  #{person.personNumber} {person.name} (Palm)
                </option>
              ))}
          </select>
        </TriggerField>
      </div>
      </details>
      <details className="trigger-section trigger-advanced" key={`client-${trigger.id}`}>
        <summary><span><b>اتصال کلاینت</b></span><ChevronDown size={18} /></summary>
        <div className="trigger-client-info">
          <div className="field">
            <label htmlFor="trigger-client-id">شناسهٔ تریگر</label>
            <div className="trigger-id-control">
              <input id="trigger-client-id" dir="ltr" readOnly value={draft.id} />
              <Button variant="soft" icon={Copy} onClick={() => void copyTriggerId()} title="کپی شناسه">{copyNotice ? "کپی شد" : "کپی"}</Button>
            </div>
          </div>
        </div>
      </details>
      {testResult && (
        <div className={`trigger-test-result ${testResult.matched ? "success" : "failure"}`} role="status">
          <Badge tone={testResult.matched ? "green" : "red"}>{testResult.matched ? "منطبق" : "منطبق نیست"}</Badge>
          <span><span>آخرین رخداد</span> #{testResult.sequence}</span>
          <span translate="no">{testResult.eventType} · {testResult.scenario}</span>
          <p translate="no">{testResult.reason}</p>
        </div>
      )}
      <ActionBar>
        <Button variant="danger" icon={Trash2} onClick={async () => { if (await confirmDelete(`تریگر «${draft.name}» حذف شود؟`)) onDelete(); }} disabled={busy || !exists}>
          حذف تریگر
        </Button>
        <>
          <Button variant="soft" icon={Play} title="تست شرط آخرین سناریوی کامل" onClick={() => void testTrigger()} disabled={testBusy || busy || !exists}>
            {!exists ? "ابتدا ذخیره کنید" : testBusy ? "در حال تست..." : "تست آخرین رخداد"}
          </Button>
          <Button icon={Save} onClick={() => onSave(draft)} disabled={busy}>
            {busy ? "در حال ذخیره..." : "ذخیره تریگر"}
          </Button>
        </>
      </ActionBar>
    </section>
  );
}

type InvocationSourceOption = readonly [value: string, label: string];

const invocationEventTypeOptions: InvocationSourceOption[] = [
  ["PlateDetected", "تشخیص پلاک"],
  ["FaceRecognized", "شناسایی چهره"],
  ["FaceUnknown", "چهره ناشناس"],
  ["PlateFaceMatched", "تطبیق پلاک و چهره"],
  ["PalmRecognized", "شناسایی کف دست"],
  ["PalmUnknown", "کف دست ناشناس"],
  ["PlatePalmMatched", "تطبیق پلاک و کف دست"],
];

function InvocationEventTypeSelect({
  value,
  onChange,
}: {
  value: string[];
  onChange: (value: string[]) => void;
}) {
  const selectedLabels = invocationEventTypeOptions
    .filter(([eventType]) => value.includes(eventType))
    .map(([, label]) => label);
  const summary = value.length === 0
    ? "همهٔ رخدادها"
    : value.length === 1
      ? selectedLabels[0] ?? value[0]
      : "چند نوع رخداد انتخاب شده";
  const toggle = (eventType: string) => {
    onChange(value.includes(eventType)
      ? value.filter((item) => item !== eventType)
      : [...value, eventType]);
  };
  return (
    <details className="invocation-event-type-picker">
      <summary>{summary}</summary>
      <div className="invocation-event-type-options">
        <label className="invocation-event-type-option">
          <input type="checkbox" checked={value.length === 0} onChange={() => onChange([])} />
          <span>همهٔ رخدادها</span>
        </label>
        {invocationEventTypeOptions.map(([eventType, label]) => (
          <label className="invocation-event-type-option" key={eventType}>
            <input type="checkbox" checked={value.includes(eventType)} onChange={() => toggle(eventType)} />
            <span>{label}</span>
          </label>
        ))}
        {value.filter((eventType) => !invocationEventTypeOptions.some(([knownType]) => knownType === eventType)).map((eventType) => (
          <label className="invocation-event-type-option" key={eventType}>
            <input type="checkbox" checked onChange={() => toggle(eventType)} />
            <span>{eventType}</span>
          </label>
        ))}
      </div>
    </details>
  );
}

const invocationSourceGroups: { label: string; options: InvocationSourceOption[] }[] = [
  {
    label: "اطلاعات رکورد",
    options: [
      ["eventId", "شناسه رکورد"],
      ["sequence", "شماره ترتیبی رکورد"],
      ["eventType", "نوع رخداد"],
      ["scenario", "سناریو"],
      ["occurredAtUtc", "زمان وقوع (UTC)"],
      ["occurredAtLocal", "زمان وقوع (محلی)"],
      ["receivedAtUtc", "زمان ثبت (UTC)"],
      ["receivedAtLocal", "زمان ثبت (محلی)"],
    ],
  },
  {
    label: "دوربین و منبع",
    options: [
      ["source.cameraId", "شناسه دوربین"],
      ["source.cameraCode", "کد دوربین"],
      ["source.cameraName", "نام دوربین"],
      ["source.serviceNodeId", "شناسه نود سرویس"],
      ["source.taskId", "شناسه پردازش"],
      ["source.taskName", "نام پردازش"],
      ["source.roiId", "شناسه ناحیه (ROI)"],
      ["source.roiName", "نام ناحیه (ROI)"],
      ["source.sourceFrameSequence", "شماره فریم منبع"],
      ["source.frameWidth", "عرض فریم"],
      ["source.frameHeight", "ارتفاع فریم"],
      ["source.associationType", "نوع ارتباط تشخیص‌ها"],
    ],
  },
  {
    label: "تشخیص پلاک",
    options: [
      ["components.plate.plateText", "متن پلاک"],
      ["components.plate.confidence", "اعتماد تشخیص پلاک"],
      ["components.plate.plateConfidence", "اعتماد خواندن پلاک"],
      ["components.plate.plateThreshold", "آستانه پلاک"],
      ["components.plate.isValidIranianPlate", "پلاک ایرانی معتبر است؟"],
      ["components.plate.recognitionConfidence", "اعتماد OCR پلاک"],
      ["components.plate.recognitionModel", "مدل خواندن پلاک"],
      ["components.plate.vehicleColor.color", "رنگ خودرو"],
      ["components.plate.vehicleColor.score", "امتیاز رنگ خودرو"],
      ["components.plate.vehicleColor.status", "وضعیت تشخیص رنگ خودرو"],
      ["components.plate.vehicleColor.model", "مدل رنگ خودرو"],
      ["components.plate.label", "برچسب تشخیص پلاک"],
      ["components.plate.trackId", "شناسه Track پلاک"],
    ],
  },
  {
    label: "تشخیص چهره",
    options: [
      ["components.face.label", "برچسب چهره"],
      ["components.face.confidence", "اعتماد تشخیص چهره"],
      ["components.face.recognitionStatus", "وضعیت شناسایی چهره"],
      ["components.face.recognition.personId", "شناسه فرد"],
      ["components.face.recognition.name", "نام فرد"],
      ["components.face.recognition.personNumber", "شماره فرد"],
      ["components.face.recognition.isUnknown", "فرد ناشناس است؟"],
      ["components.face.recognition.similarity", "شباهت چهره"],
      ["components.face.trackId", "شناسه Track چهره"],
    ],
  },
  {
    label: "تشخیص کف دست",
    options: [
      ["components.palm.label", "برچسب کف دست"],
      ["components.palm.confidence", "اعتماد تشخیص کف دست"],
      ["components.palm.recognitionStatus", "وضعیت شناسایی کف دست"],
      ["components.palm.recognition.personId", "شناسه فرد"],
      ["components.palm.recognition.name", "نام فرد"],
      ["components.palm.recognition.personNumber", "شماره فرد"],
      ["components.palm.recognition.isUnknown", "کف دست ناشناس است؟"],
      ["components.palm.recognition.similarity", "شباهت کف دست"],
      ["components.palm.trackId", "شناسه Track کف دست"],
    ],
  },
  {
    label: "تریگر",
    options: [
      ["trigger.matched", "تریگر فعال شده است؟"],
      ["trigger.cooldownApplied", "محدودیت زمانی تریگر اعمال شده؟"],
      ["trigger.matchingTriggerIds", "شناسه تریگرهای منطبق"],
    ],
  },
  {
    label: "تصاویر",
    options: [
      ["image.frame", "فریم کامل - باینری"],
      ["image.frame.rawBase64", "فریم کامل - Base64 خام"],
      ["image.frame.base64", "فریم کامل - Data URI"],
      ["image.crop.plate", "کراپ پلاک - باینری"],
      ["image.crop.plate.rawBase64", "کراپ پلاک - Base64 خام"],
      ["image.crop.plate.base64", "کراپ پلاک - Data URI"],
      ["image.crop.face", "کراپ چهره - باینری"],
      ["image.crop.face.rawBase64", "کراپ چهره - Base64 خام"],
      ["image.crop.face.base64", "کراپ چهره - Data URI"],
      ["image.crop.palm", "کراپ کف دست - باینری"],
      ["image.crop.palm.rawBase64", "کراپ کف دست - Base64 خام"],
      ["image.crop.palm.base64", "کراپ کف دست - Data URI"],
      ["image.faceAlignedCrop", "کراپ تراز شده چهره - باینری"],
      ["image.faceAlignedCrop.rawBase64", "کراپ تراز شده چهره - Base64 خام"],
      ["image.faceAlignedCrop.base64", "کراپ تراز شده چهره - Data URI"],
    ],
  },
];

const invocationSourceOptions = invocationSourceGroups.flatMap((group) => group.options);

function InvocationSourceSelect({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  const known = invocationSourceOptions.some(([source]) => source === value);
  return <div className="mapping-source-control">
    <select value={known ? value : "__custom__"} onChange={(event) => onChange(event.target.value === "__custom__" ? "" : event.target.value)}>
      <option value="__custom__">انتخاب منبع داده...</option>
      {invocationSourceGroups.map((group) => <optgroup key={group.label} label={group.label}>
        {group.options.map(([source, label]) => <option key={source} value={source}>{label}</option>)}
      </optgroup>)}
      <option value="__custom__">مسیر سفارشی...</option>
    </select>
    {!known && <input dir="ltr" value={value} onChange={(event) => onChange(event.target.value)} placeholder="مثلاً components.custom.value" />}
  </div>;
}

function blankInvocation(): InvocationDefinition {
  return {
    id: newId(), name: "فراخوانی جدید", enabled: true, type: "Web", workflowId: "", stepOrder: 0,
    dependsOnPrevious: false, cameraIds: [], eventTypes: [], triggered: null, triggerIds: [],
    minimumConfidence: null, plateTextEquals: null, timeoutSeconds: 15, maxRetries: 3, retryDelaySeconds: 30,
    web: { url: "", method: "POST", contentType: "application/json", authenticationType: "None", authenticationValue: "", headers: {} },
    sql: { provider: "Sqlite", connectionString: "", commandText: "", commandType: "Text" },
    mappings: [
      { target: "plateNumber", source: "components.plate.plateText" },
      { target: "cameraId", source: "source.cameraId" },
      { target: "detectedAt", source: "occurredAtUtc" },
      { target: "frame", source: "image.frame" },
      { target: "plateCrop", source: "image.crop.plate" },
    ],
  };
}

function Invocations() {
  const { language } = useLanguage();
  const confirmDelete = useConfirmDelete();
  const invocations = useInvocations();
  const cameras = useCameras();
  const logs = useInvocationLogs(undefined, 1000);
  const mutation = useInvocationMutation();
  const client = useQueryClient();
  const [selectedId, setSelectedId] = useState<string>();
  const [draft, setDraft] = useState<InvocationDefinition>();
  const [isNew, setIsNew] = useState(false);
  const [testBusy, setTestBusy] = useState(false);
  const [testResult, setTestResult] = useState<{ success: boolean; latestSequence: number; method: string; target: string; requestPayload?: string; responseStatusCode?: number; responseBody?: string; error?: string }>();
  const items = invocations.data?.items ?? [];

  useEffect(() => {
    if (!draft && items[0]) { setSelectedId(items[0].id); setDraft(clone(items[0])); }
  }, [items, draft]);
  const select = (item: InvocationDefinition) => { setSelectedId(item.id); setDraft(clone(item)); setIsNew(false); setTestResult(undefined); };
  const update = (patch: Partial<InvocationDefinition>) => setDraft((value) => value ? { ...value, ...patch } : value);
  const updateWeb = (patch: Partial<InvocationDefinition["web"]>) => setDraft((value) => value ? { ...value, web: { ...value.web, ...patch } } : value);
  const updateSql = (patch: Partial<InvocationDefinition["sql"]>) => setDraft((value) => value ? { ...value, sql: { ...value.sql, ...patch } } : value);
  const save = async () => { if (!draft || !draft.name.trim()) return; await mutation.mutateAsync({ value: { ...draft, name: draft.name.trim() }, create: isNew }); setIsNew(false); };
  const testLatest = async () => {
    if (!draft || isNew || testBusy) return;
    setTestBusy(true); setTestResult(undefined);
    try {
      const response = await api.testInvocation(draft.id);
      setTestResult({ success: response.result.success, latestSequence: response.latestSequence, method: response.result.method, target: response.result.target, requestPayload: response.result.requestPayload, responseStatusCode: response.result.responseStatusCode, responseBody: response.result.responseBody, error: response.result.error });
    } catch (error) {
      setTestResult({ success: false, latestSequence: 0, method: "—", target: "—", error: error instanceof Error ? error.message : "خطا در اجرای تست" });
    } finally { setTestBusy(false); }
  };
  const remove = async () => { if (!draft || isNew || !await confirmDelete("این فراخوانی حذف شود؟")) return; await api.deleteInvocation(draft.id); setDraft(undefined); setSelectedId(undefined); await client.invalidateQueries({ queryKey: keys.invocations }); };
  const addMapping = () => update({ mappings: [...(draft?.mappings ?? []), { target: "", source: "" }] });
  const patchMapping = (index: number, value: Partial<InvocationMapping>) => update({ mappings: (draft?.mappings ?? []).map((item, itemIndex) => itemIndex === index ? { ...item, ...value } : item) });
  const removeMapping = (index: number) => update({ mappings: (draft?.mappings ?? []).filter((_, itemIndex) => itemIndex !== index) });
  const toggleCamera = (cameraId: string) => {
    if (!draft) return;
    const selected = draft.cameraIds.includes(cameraId) ? draft.cameraIds.filter((item) => item !== cameraId) : [...draft.cameraIds, cameraId];
    update({ cameraIds: selected });
  };
  return (
    <>
      <PageHead title="فراخوانی‌ها"  />
      <div className="invocations-layout">
        <section className="panel invocation-list-panel">
          <div className="panel-head compact"><div><h3>تعریف‌ها</h3><span>{items.length} فراخوانی</span></div><ActionBar><Button icon={Plus} onClick={() => { const item = blankInvocation(); setDraft(item); setSelectedId(item.id); setIsNew(true); }}>جدید</Button></ActionBar></div>
          <div className="invocation-list">
            {items.map((item) => <button key={item.id} className={`invocation-row ${selectedId === item.id ? "selected" : ""}`} onClick={() => select(item)}><span className="invocation-type">{item.type === "Sql" ? "SQL" : "WEB"}</span><div><b>{item.name}</b><small>{item.workflowId ? `روند ${item.workflowId} · مرحله ${item.stepOrder}` : item.web.url || item.sql.commandText || "بدون مقصد"}</small></div><Badge tone={item.enabled ? "green" : "neutral"}>{item.enabled ? "فعال" : "خاموش"}</Badge></button>)}
            {!items.length && <Empty icon={Zap} title="فراخوانی تعریف نشده" text="برای شروع یک Web یا SQL بسازید." />}
          </div>
        </section>
        <section className="panel invocation-editor">
          {!draft ? <Empty icon={Zap} title="یک مورد را انتخاب کنید"  /> : <>
            <div className="panel-head"><div><h3>تعریف فراخوانی</h3></div><ActionBar><Button variant="soft" icon={Play} onClick={testLatest} disabled={testBusy || isNew}>{testBusy ? "در حال تست..." : "تست آخرین رکورد"}</Button><Button variant="danger" icon={Trash2} disabled={isNew || mutation.isPending} onClick={remove}>حذف فراخوانی</Button><Button variant="primary" icon={Save} onClick={save} disabled={mutation.isPending}>ذخیره</Button></ActionBar></div>
            <div className="invocation-form">
              {testResult && <div className={`invocation-test-result ${testResult.success ? "success" : "failure"}`}><Badge tone={testResult.success ? "green" : "red"}>{testResult.success ? "موفق" : "ناموفق"}</Badge><span>آخرین رکورد #{testResult.latestSequence}</span>{testResult.responseStatusCode !== undefined && <span>HTTP {testResult.responseStatusCode}</span>}<code>{testResult.error || testResult.responseBody || "بدون پاسخ متنی"}</code></div>}
              {testResult && !testResult.success && <div className="invocation-test-debug"><div><b>Request</b><code dir="ltr">{testResult.method} {testResult.target}</code></div><div><b>Payload</b><pre dir="ltr">{testResult.requestPayload || "بدون Payload"}</pre></div>{testResult.responseBody && <div><b>Response</b><pre dir="ltr">{testResult.responseBody}</pre></div>}</div>}
              <div className="form-grid invocation-meta-grid">
                <Field label="نام"><input value={draft.name} onChange={(e) => update({ name: e.target.value })} /></Field>
                <Field label="نوع"><select value={draft.type} onChange={(e) => update({ type: e.target.value })}><option value="Web">Web API</option><option value="Sql">SQL</option></select></Field>
                <Field label="وضعیت"><Toggle checked={draft.enabled} onChange={(enabled) => update({ enabled })} /></Field>
                <Field label="روند اجرا" hint="برای زنجیره، مقدار مشترک بدهید"><input dir="ltr" value={draft.workflowId} onChange={(e) => update({ workflowId: e.target.value })} placeholder="workflow-1" /></Field>
                <Field label="ترتیب مرحله"><input type="number" min="0" value={draft.stepOrder} onChange={(e) => update({ stepOrder: Number(e.target.value) || 0 })} /></Field>
                <Field label="وابسته به مرحله قبل"><Toggle checked={draft.dependsOnPrevious} onChange={(dependsOnPrevious) => update({ dependsOnPrevious })} /></Field>
              </div>
              {draft.type === "Web" ? <div className="invocation-destination">
                <h4>مقصد Web API</h4><div className="form-grid invocation-web-grid"><Field label="URL" wide><input dir="ltr" value={draft.web.url} onChange={(e) => updateWeb({ url: e.target.value })} placeholder="https://server/api/detections" /></Field><Field label="متد"><select value={draft.web.method} onChange={(e) => updateWeb({ method: e.target.value })}><option>POST</option><option>GET</option></select></Field><Field label="Content-Type"><select value={draft.web.contentType} onChange={(e) => updateWeb({ contentType: e.target.value })}><option>application/json</option><option>application/x-www-form-urlencoded</option></select></Field><Field label="احراز هویت"><select value={draft.web.authenticationType} onChange={(e) => updateWeb({ authenticationType: e.target.value })}><option>None</option><option>Bearer</option><option>ApiKey</option><option>Basic</option></select></Field><Field label="Token / مقدار"><input dir="ltr" type="password" value={draft.web.authenticationValue} onChange={(e) => updateWeb({ authenticationValue: e.target.value })} /></Field></div>
              </div> : <div className="invocation-destination"><h4>مقصد SQL</h4><div className="form-grid invocation-sql-grid"><Field label="Provider"><select value={draft.sql.provider} onChange={(e) => updateSql({ provider: e.target.value })}><option>Sqlite</option><option>SqlServer</option></select></Field><Field label="نوع دستور"><select value={draft.sql.commandType} onChange={(e) => updateSql({ commandType: e.target.value })}><option>Text</option><option>StoredProcedure</option></select></Field><Field label="Connection String" wide><input dir="ltr" value={draft.sql.connectionString} onChange={(e) => updateSql({ connectionString: e.target.value })} /></Field><Field label="دستور / نام Procedure" wide><textarea dir="ltr" rows={3} value={draft.sql.commandText} onChange={(e) => updateSql({ commandText: e.target.value })} placeholder="EXEC dbo.SaveDetection @plateNumber, @frameBase64" /></Field></div></div>}
              <div className="invocation-destination"><h4>فیلتر اجرا</h4><div className="camera-filter"><span>دوربین‌ها:</span>{(cameras.data ?? []).map((camera) => <label key={camera.id} className="scope-chip"><input type="checkbox" checked={draft.cameraIds.includes(camera.id)} onChange={() => toggleCamera(camera.id)} />{camera.name}</label>)}{!(cameras.data ?? []).length && <small>دوربینی پیدا نشد</small>}</div><div className="form-grid invocation-filter-grid"><Field label="فقط تریگر؟"><select value={draft.triggered === null || draft.triggered === undefined ? "all" : draft.triggered ? "yes" : "no"} onChange={(e) => update({ triggered: e.target.value === "all" ? null : e.target.value === "yes" })}><option value="all">همه رکوردها</option><option value="yes">فقط همراه تریگر</option><option value="no">فقط معمولی</option></select></Field><Field label="حداقل Confidence"><input type="number" min="0" max="100" value={draft.minimumConfidence ?? ""} onChange={(e) => update({ minimumConfidence: e.target.value === "" ? null : Number(e.target.value) })} /></Field><Field label="پلاک مشخص"><input dir="ltr" value={draft.plateTextEquals ?? ""} onChange={(e) => update({ plateTextEquals: e.target.value || null })} /></Field><Field label="نوع رخدادها"><InvocationEventTypeSelect value={draft.eventTypes} onChange={(eventTypes) => update({ eventTypes })} /></Field><Field label="شناسه تریگرها" hint="با کاما جدا کنید"><input dir="ltr" value={draft.triggerIds.join(", ")} onChange={(e) => update({ triggerIds: e.target.value.split(",").map((item) => item.trim()).filter(Boolean) })} /></Field></div></div>
              <div className="invocation-destination"><div className="section-title-row"><div><h4>Mapping ورودی</h4></div><ActionBar><Button variant="soft" icon={Plus} onClick={addMapping}>فیلد</Button></ActionBar></div><div className="mapping-list"><RecordActionScope key={`${draft.id}:${draft.mappings.length}`}>{draft.mappings.map((mapping, index) => <div className="mapping-row selectable-record" key={index}><input dir="ltr" placeholder="فیلد مقصد" value={mapping.target} onChange={(e) => patchMapping(index, { target: e.target.value })} /><span>←</span><InvocationSourceSelect value={mapping.source} onChange={(source) => patchMapping(index, { source })} /><input placeholder="مقدار پیش‌فرض" value={mapping.defaultValue ?? ""} onChange={(e) => patchMapping(index, { defaultValue: e.target.value })} /><RecordActions id={String(index)} label={mapping.target || `Mapping ${index + 1}`}><Button variant="danger" icon={Trash2} onClick={async () => { if (await confirmDelete("فیلد انتخاب‌شده حذف شود؟")) removeMapping(index); }}>حذف فیلد</Button></RecordActions></div>)}</RecordActionScope></div></div>
              <div className="form-grid invocation-retry-grid"><Field label="Timeout (ثانیه)"><input type="number" min="1" value={draft.timeoutSeconds} onChange={(e) => update({ timeoutSeconds: Number(e.target.value) || 15 })} /></Field><Field label="تعداد Retry"><input type="number" min="0" value={draft.maxRetries} onChange={(e) => update({ maxRetries: Number(e.target.value) || 0 })} /></Field><Field label="فاصله Retry (ثانیه)"><input type="number" min="1" value={draft.retryDelaySeconds} onChange={(e) => update({ retryDelaySeconds: Number(e.target.value) || 30 })} /></Field></div>
            </div>
          </>}
        </section>
      </div>
      <section className="panel invocation-log-panel">
        <div className="panel-head compact"><h3>لاگ نتیجه فراخوانی‌ها</h3><Button variant="ghost" icon={RefreshCw} onClick={() => void logs.refetch()}>به‌روزرسانی</Button></div>
        <DataTable className="app-grid" value={(logs.data ?? []).slice(0, 30)} dataKey="logId" size="small" showGridlines rowHover
          tableStyle={{ minWidth: '1200px' }} aria-label={translateText("لاگ نتیجه فراخوانی‌ها", language)}
          emptyMessage={translateText("لاگی وجود ندارد", language)}>
          <Column header={translateText("وضعیت", language)} body={(log: InvocationLog) =>
            <Badge tone={log.status === "Succeeded" ? "green" : log.status === "Failed" ? "red" : "amber"}>{log.status}</Badge>} />
          <Column field="invocationName" header={translateText("فراخوانی", language)} body={(log: InvocationLog) => <bdi>{log.invocationName}</bdi>} />
          <Column field="method" header={translateText("روش", language)} />
          <Column header={translateText("زمان وقوع رخداد", language)} body={(log: InvocationLog) => <time dateTime={log.occurredAtUtc}>{fmtUtcDate(log.occurredAtUtc)}</time>} />
          <Column header={translateText("زمان پایان ارسال", language)} body={(log: InvocationLog) =>
            <time dateTime={effectiveInvocationCompletedAt(log)}>{fmtUtcDate(effectiveInvocationCompletedAt(log))}</time>} />
          <Column header={translateText("مدت ارسال", language)} body={(log: InvocationLog) => <bdi>{fmtSendDuration(log.occurredAtUtc, effectiveInvocationCompletedAt(log))}</bdi>} />
          <Column field="attempt" header={translateText("تلاش", language)} />
          <Column header={translateText("پاسخ", language)} body={(log: InvocationLog) =>
            <span className="grid-summary" dir="auto" title={log.error || log.responseBody || ""}>{log.error || log.responseBody || translateText("بدون پاسخ متنی", language)}</span>} />
          <Column header={translateText("عملیات", language)} body={(log: InvocationLog) => log.status === "Failed" &&
            <button type="button" className="grid-link" onClick={() => void api.retryInvocationJob(log.jobId).then(() => logs.refetch())}>{translateText("تلاش مجدد", language)}</button>} />
        </DataTable>
      </section>
    </>
  );
}

function SettingsPage() {
  const { language } = useLanguage();
  const rejectedPlatesLabel = translateText("ثبت تشخیص‌های نادرست پلاک", language);
  const rejectedBoxConfidenceLabel = translateText("حداقل اطمینان کادر برای ثبت پلاک نادرست", language);
  const query = useSettings();
  const caps = useCapabilities();
  const models = useModels();
  const mutation = useMutation({
    mutationFn: (body: { revision: number; service: ServiceSettings }) => api.saveSettings(body),
    onSuccess: () => void query.refetch(),
  });
  const reload = useMutation({ mutationFn: api.reload });
  const [draft, setDraft] = useState<{
    revision: number;
    service: ServiceSettings;
  }>();
  const [tab, setTab] = useState<"runtime" | "security" | "capabilities" | "database">(
    "runtime",
  );
  useEffect(() => {
    if (query.data)
      setDraft({
        revision: query.data.revision,
        service: clone(query.data.service),
      });
  }, [query.data]);
  if (query.isLoading || !draft) return <Loading />;
  const service = draft.service;
  const rejectedBoxConfidence = service.runtime.rejectedPlateMinimumBoxConfidence ?? 0.80;
  const rejectedBoxPercent = rejectedBoxConfidence.toLocaleString(language, { style: "percent", maximumFractionDigits: 2 });
  const setService = (next: ServiceSettings) =>
    setDraft({ ...draft, service: next });
  return (
    <>
      <PageHead
        title="تنظیمات سرویس"
        action={
          tab !== "database" && <ActionBar>
            <Button
              variant="soft"
              icon={RefreshCw}
              onClick={() => reload.mutate()}
            >
              Reload runtime
            </Button>
            <Button
              icon={Save}
              disabled={mutation.isPending}
              onClick={() => mutation.mutate(draft)}
            >
              ذخیره همهٔ تنظیمات
            </Button>
          </ActionBar>
        }
      />
      <div className="tab-bar settings-tabs">
        <button className={tab === "database" ? "active" : ""} onClick={() => setTab("database")}>
          <Database size={16} />نگهداری دیتابیس
        </button>
        <button
          className={tab === "runtime" ? "active" : ""}
          onClick={() => setTab("runtime")}
        >
          <Gauge size={16} />
          زمان اجرا و نگهداری
        </button>
        <button
          className={tab === "security" ? "active" : ""}
          onClick={() => setTab("security")}
        >
          <ShieldCheck size={16} />
          HTTP و امنیت
        </button>
        <button
          className={tab === "capabilities" ? "active" : ""}
          onClick={() => setTab("capabilities")}
        >
          <CircleGauge size={16} />
          قابلیت و مدل
        </button>
      </div>
      {tab === "database" && <DatabaseMaintenancePanel />}
      {tab === "runtime" && (
        <div className="settings-page-grid">
          <section className="panel">
            <div className="panel-head">
              <div>
                <h3>Runtime</h3>
                <span>Revision فعلی: {draft.revision}</span>
              </div>
            </div>
            <div className="settings-sections">
              <SettingLine
                label="شروع خودکار دوربین‌ها"
                control={
                  <Toggle
                    checked={service.runtime.autoStartCameras}
                    onChange={(value) =>
                      setService({
                        ...service,
                        runtime: {
                          ...service.runtime,
                          autoStartCameras: value,
                        },
                      })
                    }
                  />
                }
              />
              <SettingLine
                label={rejectedPlatesLabel}
                control={<Toggle ariaLabel={rejectedPlatesLabel} checked={service.runtime.recordRejectedPlates ?? true}
                  onChange={value => setService({ ...service, runtime: { ...service.runtime, recordRejectedPlates: value } })} />}
              />
              <SettingLine
                label={rejectedBoxConfidenceLabel}
                text={rejectedBoxPercent}
                control={<input type="range" min="0" max="1" step="0.01"
                  aria-label={rejectedBoxConfidenceLabel} aria-valuetext={rejectedBoxPercent}
                  disabled={service.runtime.recordRejectedPlates === false} value={rejectedBoxConfidence}
                  onChange={e => setService({ ...service, runtime: {
                    ...service.runtime, rejectedPlateMinimumBoxConfidence: e.target.valueAsNumber,
                  } })} />}
              />
              <SettingLine
                label="Preview FPS"
                control={
                  <input
                    className="small-input"
                    type="number"
                    value={service.runtime.previewFps}
                    onChange={(e) =>
                      setService({
                        ...service,
                        runtime: {
                          ...service.runtime,
                          previewFps: Number(e.target.value),
                        },
                      })
                    }
                  />
                }
              />
              <SettingLine
                label="ظرفیت صف ثبت تشخیص"
                text="۱ تا ۸"
                control={
                  <input
                    className="small-input"
                    type="number"
                    min="1"
                    max="8"
                    value={Math.min(8, Math.max(1, service.runtime.maxEventQueueLength))}
                    onChange={(e) =>
                      setService({
                        ...service,
                        runtime: {
                          ...service.runtime,
                          maxEventQueueLength: Number(e.target.value),
                        },
                      })
                    }
                  />
                }
              />
              <SettingLine
                label="Association فقط داخل همان ROI"
                control={
                  <Toggle
                    checked={service.association.requireSameRoi}
                    onChange={(value) =>
                      setService({
                        ...service,
                        association: {
                          ...service.association,
                          requireSameRoi: value,
                        },
                      })
                    }
                  />
                }
              />
            </div>
          </section>
          <section className="panel">
            <div className="panel-head">
              <div>
                <h3>Retention</h3>
              </div>
              <Archive size={18} />
            </div>
            <div className="settings-sections">
              <SettingLine
                label="نگهداری رخدادها (روز)"
                control={
                  <input
                    className="small-input"
                    type="number"
                    value={service.retention.eventDays}
                    onChange={(e) =>
                      setService({
                        ...service,
                        retention: {
                          ...service.retention,
                          eventDays: Number(e.target.value),
                        },
                      })
                    }
                  />
                }
              />
              <SettingLine
                label="نگهداری تصاویر (روز)"
                control={
                  <input
                    className="small-input"
                    type="number"
                    value={service.retention.artifactDays}
                    onChange={(e) =>
                      setService({
                        ...service,
                        retention: {
                          ...service.retention,
                          artifactDays: Number(e.target.value),
                        },
                      })
                    }
                  />
                }
              />
              <SettingLine
                label="تلاش مجدد ارسال (روز)"
                control={
                  <input
                    className="small-input"
                    type="number"
                    value={service.retention.webhookRetryDays}
                    onChange={(e) =>
                      setService({
                        ...service,
                        retention: {
                          ...service.retention,
                          webhookRetryDays: Number(e.target.value),
                        },
                      })
                    }
                  />
                }
              />
            </div>
          </section>
        </div>
      )}
      {tab === "security" && (
        <div className="settings-page-grid">
          <section className="panel">
            <div className="panel-head">
              <div>
                <h3>HTTP listener</h3>
              </div>
              <Wifi size={18} />
            </div>
            <div className="settings-sections">
              <div className="setting-line">
                <div>
                  <b>Listen URLs</b>
                  <span>هر آدرس در یک خط</span>
                </div>
                <textarea
                  className="url-box"
                  value={service.http.listenUrls.join("\n")}
                  onChange={(e) =>
                    setService({
                      ...service,
                      http: {
                        ...service.http,
                        listenUrls: e.target.value
                          .split(/\r?\n/)
                          .filter(Boolean),
                      },
                    })
                  }
                />
              </div>
              <div className="setting-line">
                <div>
                  <b>CORS origins</b>
                  <span>هر آدرس در یک خط؛ نیازمند راه‌اندازی مجدد سرویس</span>
                </div>
                <textarea
                  className="url-box"
                  value={service.http.corsOrigins.join("\n")}
                  onChange={(e) =>
                    setService({
                      ...service,
                      http: {
                        ...service.http,
                        corsOrigins: e.target.value.split(/\r?\n/).filter(Boolean),
                      },
                    })
                  }
                />
              </div>
            </div>
          </section>
          <section className="panel">
            <div className="panel-head">
              <div>
                <h3>API security</h3>
              </div>
              <ShieldCheck size={18} />
            </div>
            <div className="settings-sections">
              <div className="setting-line">
                <div>
                  <b>Allow loopback without API key</b>
                </div>
                <Toggle
                  checked={service.security.allowLoopbackWithoutApiKey}
                  onChange={(value) =>
                    setService({
                      ...service,
                      security: {
                        ...service.security,
                        allowLoopbackWithoutApiKey: value,
                      },
                    })
                  }
                />
              </div>
              <div className="setting-line">
                <div>
                  <b>API key</b>
                  <span dir="ltr">X-Hsh-Api-Key</span>
                </div>
                <input
                  className="api-key-box"
                  dir="ltr"
                  value={service.security.apiKey}
                  onChange={(e) =>
                    setService({
                      ...service,
                      security: { ...service.security, apiKey: e.target.value },
                    })
                  }
                />
              </div>
            </div>
          </section>
        </div>
      )}
      {tab === "capabilities" && (
        <div className="settings-page-grid">
          <section className="panel">
            <div className="panel-head">
              <div>
                <h3>Processing modules</h3>
              </div>
            </div>
            <div className="capability-list">
              {caps.data?.map((cap) => (
                <div className="capability" key={cap.type}>
                  <div className="capability-icon">
                    {cap.kind === "Face" ? (
                      <UserRound size={17} />
                    ) : (
                      <Radio size={17} />
                    )}
                  </div>
                  <div>
                    <b>{cap.displayName}</b>
                    <span>
                      {cap.type} · {cap.optionsType?.split(".").pop()}
                    </span>
                    {cap.availabilityMessage && (
                      <small className="block-muted">
                        {cap.availabilityMessage}
                      </small>
                    )}
                  </div>
                  <Badge tone={cap.available === false ? "red" : "green"}>
                    {cap.available === false ? "unavailable" : "available"}
                  </Badge>
                </div>
              ))}
            </div>
          </section>
          <section className="panel">
            <div className="panel-head">
              <div>
                <h3>Model inventory</h3>
              </div>
              <Download size={18} />
            </div>
            <DataTable className="app-grid" value={models.data ?? []} dataKey="relativePath" size="small" showGridlines rowHover
              tableStyle={{ minWidth: '420px' }} aria-label="Model inventory" emptyMessage={translateText("مدلی پیدا نشد", language)}>
              <Column field="name" header={translateText("مدل", language)} body={(model: ModelInfo) => <bdi>{model.name}</bdi>} />
              <Column field="module" header={language === "fa" ? "ماژول" : "Module"} />
              <Column header={language === "fa" ? "قالب" : "Format"} body={(model: ModelInfo) => model.packaged ? "HSH package" : "legacy ONNX"} />
            </DataTable>
          </section>
        </div>
      )}
    </>
  );
}
function SettingLine({
  label,
  text,
  control,
}: {
  label: string;
  text?: string;
  control: React.ReactNode;
}) {
  return (
    <div className="setting-line">
      <div>
        <b>{label}</b>
        {text && <span>{text}</span>}
      </div>
      {control}
    </div>
  );
}

export default App;
