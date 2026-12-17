/**
 * Five-dot spark used for an in-progress session (sidebar).
 * Pattern matches the reference pill: a 2×2 cluster plus a trailing lower-right dot.
 */
export function ActivitySparkIcon({
  className,
  title,
}: {
  className?: string;
  title?: string;
}) {
  return (
    <span
      className={`activity-spark${className ? ` ${className}` : ""}`}
      role="img"
      aria-label={title || "Running"}
      title={title}
    >
      <span className="activity-spark-dot" data-i="0" />
      <span className="activity-spark-dot" data-i="1" />
      <span className="activity-spark-dot" data-i="2" />
      <span className="activity-spark-dot" data-i="3" />
      <span className="activity-spark-dot" data-i="4" />
    </span>
  );
}
