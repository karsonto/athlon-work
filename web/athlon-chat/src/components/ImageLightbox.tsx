import { useEffect } from "react";
import { X } from "lucide-react";
import { timelineStore } from "../state/timelineStore";

export function ImageLightbox({
  src,
  alt,
}: {
  src: string | null;
  alt: string;
}) {
  useEffect(() => {
    if (!src) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape") timelineStore.closeLightbox();
    };
    document.addEventListener("keydown", onKeyDown);
    return () => document.removeEventListener("keydown", onKeyDown);
  }, [src]);

  if (!src) return null;

  return (
    <div id="image-lightbox" className="image-lightbox">
      <button
        type="button"
        className="image-lightbox-backdrop"
        aria-label="Close"
        onClick={() => timelineStore.closeLightbox()}
      />
      <img className="image-lightbox-img" src={src} alt={alt} />
      <button
        type="button"
        className="image-lightbox-close"
        aria-label="Close"
        onClick={() => timelineStore.closeLightbox()}
      >
        <X size={18} />
      </button>
    </div>
  );
}
