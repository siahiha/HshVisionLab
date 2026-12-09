import { rejectedArtifactPath } from "./api";
import { AuthenticatedImage } from "./AuthenticatedImage";
import type { Artifact } from "./types";

export function RejectedPlateImage({ eventId, image, label, openable = false }: {
  eventId: string; image: Artifact; label: string; openable?: boolean;
}) {
  const path = rejectedArtifactPath(eventId, image.artifactId, image.downloadUrl);
  return <AuthenticatedImage path={path} label={label} openable={openable} />;
}
