/**
 * Particle orb for the model "Thinking…" state — a ring of dots with staggered shimmer.
 */
export function ThinkingOrbIcon({
  className,
  title,
}: {
  className?: string;
  title?: string;
}) {
  return (
    <span
      className={`thinking-orb${className ? ` ${className}` : ""}`}
      role="img"
      aria-label={title || "Thinking"}
      title={title}
    >
      {Array.from({ length: 8 }, (_, i) => (
        <span key={i} className="thinking-orb-dot" style={{ ["--i" as string]: i }} />
      ))}
    </span>
  );
}
