export type Id = string;
export interface CameraStatus {
  id: Id;
  name: string;
  enabled: boolean;
  running: boolean;
  fps: number;
  inferenceMs: number;
  droppedFrames: number;
  width: number;
  height: number;
  sourceState: string;
  configuredRoiCount: number;
  configuredTaskCount: number;
  activePipelineCount: number;
  processingState: string;
  canWhep: boolean;
  canLivePreview?: boolean;
}
export interface RoiPoint {
  x: number;
  y: number;
}
export interface ProcessingTask {
  id: Id;
  type: string;
  name: string;
  enabled: boolean;
  maxFps: number;
  threads: number;
  options: Record<string, unknown>;
  executionMode?: "Inline" | "TrackAndQueue";
  recognitionDefinitionId?: string;
  vehicleColor?: Partial<VehicleColorSettings>;
}
export interface VehicleColorSettings {
  enabled: boolean;
  modelFile: string;
  vehicleDetectorModelFile: string;
  vehicleDetectionConfidence: number;
  vehicleNmsIoU: number;
  maxFps: number;
  trackTimeoutMs: number;
  medianFilterEnabled: boolean;
  drawSampleRegion: boolean;
}
export interface NamedRoi {
  id: Id;
  name: string;
  enabled: boolean;
  processingMode: "Sequential" | "Parallel";
  points: RoiPoint[];
  processing: ProcessingTask[];
}
export interface CameraSettings {
  id: Id;
  name: string;
  enabled: boolean;
  cameraCode?: string;
  sourceUrl: string;
  modelFile: string;
  plateEnabled: boolean;
  faceEnabled: boolean;
  faceRecognitionEnabled: boolean;
  transport: string;
  reconnectDelaySec: number;
  drawBoxes: boolean;
  detectionOverlayHoldMs: number;
  motionGateEnabled: boolean;
  motionFps: number;
  motionThreshold: number;
  motionChangedPercent: number;
  motionRoiScalePercent: number;
  motionHoldMs: number;
  activeDetectionFps: number;
  idleDetectionFps: number;
  maxFps: number;
  threads: number;
  inputSize: number;
  confidence: number;
  nmsIoU: number;
  platePreprocessing: string;
  faceModelFile: string;
  faceInputSize: number;
  faceConfidence: number;
  faceRecordConfidence: number;
  faceRecognitionModelFile: string;
  faceRecognitionThreshold: number;
  faceMatchIou: number;
  faceTrackMaxMisses: number;
  facePreprocessing: string;
  faceMaxFps: number;
  faceNmsThreshold: number;
  faceTopK: number;
  faceUnknownMatchThreshold: number;
  faceEventCooldownSeconds: number;
  trackMaxMisses: number;
  processingSchemaVersion: number;
  rois: NamedRoi[];
  recognitionDefinitions?: {
    id: string;
    name: string;
    kind: string;
    revision: number;
    supplementaryOcr?: boolean;
  }[];
  [key: string]: unknown;
}
import type { DatabaseMaintenanceSettings } from './databaseMaintenance';

export interface ServiceSettings {
  schemaVersion: number;
  revision: number;
  serviceNodeId: string;
  http: { listenUrls: string[]; corsOrigins: string[] };
  security: { apiKey: string; allowLoopbackWithoutApiKey: boolean };
  runtime: {
    autoStartCameras: boolean;
    recordRejectedPlates?: boolean;
    rejectedPlateMinimumBoxConfidence?: number;
    previewFps: number;
    maxEventQueueLength: number;
  };
  association: {
    maxWindowMs: number;
    requireSameRoi: boolean;
  };
  retention: {
    eventDays: number;
    artifactDays: number;
    webhookRetryDays: number;
  };
  historySubscription: ClientSubscription;
  databaseMaintenance?: DatabaseMaintenanceSettings;
  triggers: TriggerDefinition[];
  invocations: InvocationDefinition[];
}
export interface SettingsResponse {
  revision: number;
  detection: {
    cameras: CameraSettings[];
    selectedCameraId?: string;
    [key: string]: unknown;
  };
  service: ServiceSettings;
}
export interface ModelInfo {
  name: string;
  relativePath: string;
  module: string;
  capability?: string;
  detectorKind?: string;
  ocrDecoder?: string;
  ocrAlphabet?: string;
  inputSizes?: number[];
  inputWidth?: number;
  inputHeight?: number;
  colorContract?: { colorOrder: string; scale: number; mean: number[]; std: number[]; labels: string[] };
  packaged: boolean;
}
export interface TriggerAction {
  type: string;
  target?: string;
  enabled: boolean;
}
export interface TriggerDefinition {
  id: Id;
  name: string;
  enabled: boolean;
  cameraIds: string[];
  taskIds: string[];
  kinds: string[];
  scenarioIds?: string[];
  includeFace?: boolean;
  includePlate?: boolean;
  includePalm?: boolean;
  includeArtifacts?: boolean;
  labelEquals?: string;
  identityId?: string;
  plateTextEquals?: string;
  minimumConfidence?: number;
  cooldownSeconds: number;
  actions: TriggerAction[];
}
export interface TriggerTestEvaluationResult {
  matched: boolean;
  reason: string;
  eventId: string;
  sequence: number;
  eventType: string;
  scenario: string;
  cameraId: string;
  plateText?: string;
  failedChecks: string[];
}
export interface InvocationMapping {
  target: string;
  source: string;
  defaultValue?: string;
}
export interface InvocationDefinition {
  id: Id;
  name: string;
  enabled: boolean;
  type: "Web" | "Sql" | string;
  workflowId: string;
  stepOrder: number;
  dependsOnPrevious: boolean;
  cameraIds: string[];
  eventTypes: string[];
  triggered?: boolean | null;
  triggerIds: string[];
  minimumConfidence?: number | null;
  plateTextEquals?: string | null;
  timeoutSeconds: number;
  maxRetries: number;
  retryDelaySeconds: number;
  web: {
    url: string;
    method: "GET" | "POST" | string;
    contentType: string;
    authenticationType: string;
    authenticationValue: string;
    headers: Record<string, string>;
  };
  sql: {
    provider: string;
    connectionString: string;
    commandText: string;
    commandType: string;
  };
  mappings: InvocationMapping[];
}
export interface InvocationLog {
  logId: number;
  jobId: number;
  eventSequence: number;
  eventId: string;
  invocationId: string;
  invocationName: string;
  stepOrder: number;
  status: string;
  attempt: number;
  startedAtUtc: string;
  completedAtUtc?: string;
  method: string;
  target: string;
  requestPayload?: string;
  responseStatusCode?: number;
  responseBody?: string;
  error?: string;
  occurredAtUtc?: string;
}
export interface ClientSubscriptionProfile {
  id: string;
  name: string;
  mode: "All" | "Plate" | "Palm" | "KnownFace" | "KnownPalm";
  cameraIds: string[];
  roiIds: string[];
  faceRequired: boolean;
  plateRequired: boolean;
  palmRequired: boolean;
  includeFace: boolean;
  includePlate: boolean;
  includePalm: boolean;
  includeUnknownFace: boolean;
  includeUnknownPalm: boolean;
  includeArtifacts: boolean;
  windowMs: number;
  cooldownSeconds: number;
}
export interface ClientSubscription {
  profiles: ClientSubscriptionProfile[];
}
export interface Artifact {
  artifactId: Id;
  type: string;
  contentType: string;
  width: number;
  height: number;
  sourceFrameSequence: number;
  sha256: string;
  sizeBytes: number;
  retentionUntilUtc: string;
  relativePath: string;
  downloadUrl: string;
}
export interface DetectionEvent {
  recordKind?: 'Detection' | 'Scenario' | 'Legacy' | 'RejectedPlate';
  scenarioId?: string;
  scenarioName?: string;
  detectionIds?: Record<string, number>;
  eventId: Id;
  sequence: number;
  payloadVersion: number;
  eventType: string;
  scenario: string;
  occurredAtUtc: string;
  receivedAtUtc: string;
  source: Record<string, unknown>;
  trigger: Record<string, unknown>;
  components: Record<string, Record<string, unknown>>;
  artifacts: Artifact[];
}
export interface FaceIdentity {
  id: Id;
  name: string;
  isUnknown: boolean;
  personNumber: number;
  createdAtUtc: string;
  updatedAtUtc: string;
  samples: FaceSample[];
}
export interface FaceSample {
  id: Id;
  personId: Id;
  personNumber: number;
  personName: string;
  sampleNumber: number;
  originalFileName: string;
  fileExtension: string;
  createdAtUtc: string;
  detectionConfidence: number;
  faceImage?: number[];
  embedding?: number[];
}
export interface FaceSimilarityPair {
  left: FaceSample;
  right: FaceSample;
  similarity: number;
}
export interface PalmSample {
  id: Id;
  personId: Id;
  personNumber: number;
  personName: string;
  sampleNumber: number;
  originalFileName: string;
  createdAtUtc: string;
  detectionConfidence: number;
  palmImage?: number[];
  embedding?: number[];
}
export interface PalmIdentity {
  id: Id;
  name: string;
  isUnknown: boolean;
  personNumber: number;
  createdAtUtc: string;
  updatedAtUtc: string;
  samples: PalmSample[];
}
export interface PalmSimilarityPair {
  left: PalmSample;
  right: PalmSample;
  similarity: number;
}
export interface PalmPersonSummary {
  personId: Id;
  sampleCount: number;
}
export interface PersonPlate {
  id: Id;
  personId: Id;
  plateText: string;
  normalizedText: string;
  isPrimary: boolean;
  notes: string;
  createdAtUtc: string;
  updatedAtUtc: string;
}
export interface FaceDatabaseHealth {
  databasePath: string;
  people: number;
  samples: number;
  sizeBytes: number;
}
export interface Capability {
  type: string;
  displayName: string;
  kind: string;
  optionsType?: string;
  editorKey: string;
  available?: boolean;
  availabilityMessage?: string;
}
export interface ServiceStatus {
  ready: boolean;
  revision: number;
  serviceNodeId: string;
  license: { isValid: boolean; message: string; features?: string };
  cameras: CameraStatus[];
  eventSequence: number;
}
export interface WebRtcAnswer {
  sessionId: string;
  type: string;
  sdp: string;
  supportsViewportUpdates?: boolean;
}
export interface WebRtcPreviewDemand {
  maxWidth?: number;
  maxHeight?: number;
}
export interface WebRtcOffer extends WebRtcPreviewDemand {
  type: string;
  sdp: string;
}
export interface LiveOverlayPoint { x: number; y: number; }
export interface LiveOverlayRect { x: number; y: number; width: number; height: number; }
export interface LiveOverlayRoi { id: string; name: string; enabled: boolean; points: LiveOverlayPoint[]; }
export interface LiveOverlayDetection {
  kind: string;
  label: string;
  text?: string | null;
  confidence: number;
  bounds: LiveOverlayRect;
  trackId?: number | null;
  accepted: boolean;
}
export interface LiveOverlayPrimitive {
  kind: string;
  points: LiveOverlayPoint[];
  bounds: LiveOverlayRect;
  radius: number;
  red: number;
  green: number;
  blue: number;
  thickness: number;
  filled: boolean;
}
export interface LiveOverlaySnapshot {
  width: number;
  height: number;
  rois: LiveOverlayRoi[];
  motionRois: LiveOverlayRoi[];
  detections: LiveOverlayDetection[];
  processingOverlays: LiveOverlayPrimitive[];
  updatedUtc: string;
}
