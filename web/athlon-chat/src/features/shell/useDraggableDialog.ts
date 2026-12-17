import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type CSSProperties,
  type MouseEvent as ReactMouseEvent,
  type PointerEvent as ReactPointerEvent,
} from "react";

function isInteractiveTarget(target: EventTarget | null): boolean {
  if (!(target instanceof Element)) return false;
  return Boolean(
    target.closest(
      "button, a, input, textarea, select, option, label, [role='button'], [role='slider'], [role='switch'], [contenteditable='true']"
    )
  );
}

type DragPoint = {
  startX: number;
  startY: number;
  origX: number;
  origY: number;
};

/**
 * Drag a centered modal panel by its header/handle via translate offset.
 * Document-level move/up keeps dragging even when the cursor leaves the handle.
 * Resets when `active` becomes false (modal closed).
 */
export function useDraggableDialog(active = true) {
  const [offset, setOffset] = useState({ x: 0, y: 0 });
  const offsetRef = useRef(offset);
  const dragRef = useRef<DragPoint | null>(null);

  useEffect(() => {
    offsetRef.current = offset;
  }, [offset]);

  useEffect(() => {
    if (!active) {
      setOffset({ x: 0, y: 0 });
      dragRef.current = null;
    }
  }, [active]);

  useEffect(() => {
    const onMove = (event: PointerEvent | MouseEvent) => {
      const drag = dragRef.current;
      if (!drag) return;
      const clientX = Number(event.clientX) || 0;
      const clientY = Number(event.clientY) || 0;
      setOffset({
        x: drag.origX + (clientX - drag.startX),
        y: drag.origY + (clientY - drag.startY),
      });
    };

    const onUp = () => {
      dragRef.current = null;
    };

    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onUp);
    window.addEventListener("pointercancel", onUp);
    window.addEventListener("mousemove", onMove);
    window.addEventListener("mouseup", onUp);
    return () => {
      window.removeEventListener("pointermove", onMove);
      window.removeEventListener("pointerup", onUp);
      window.removeEventListener("pointercancel", onUp);
      window.removeEventListener("mousemove", onMove);
      window.removeEventListener("mouseup", onUp);
    };
  }, []);

  const beginDrag = useCallback(
    (
      target: EventTarget | null,
      currentTarget: HTMLElement,
      clientX: number,
      clientY: number,
      button: number | undefined,
      pointerId?: number
    ) => {
      if (!active || (typeof button === "number" && button > 0) || isInteractiveTarget(target)) {
        return false;
      }
      const current = offsetRef.current;
      dragRef.current = {
        startX: clientX,
        startY: clientY,
        origX: current.x,
        origY: current.y,
      };
      if (typeof pointerId === "number") {
        try {
          currentTarget.setPointerCapture(pointerId);
        } catch {
          /* jsdom / already captured */
        }
      }
      return true;
    },
    [active]
  );

  const onPointerDown = useCallback(
    (event: ReactPointerEvent<HTMLElement>) => {
      if (
        beginDrag(
          event.target,
          event.currentTarget,
          Number(event.clientX) || 0,
          Number(event.clientY) || 0,
          event.button,
          event.pointerId
        )
      ) {
        event.preventDefault();
      }
    },
    [beginDrag]
  );

  const onMouseDown = useCallback(
    (event: ReactMouseEvent<HTMLElement>) => {
      if (
        beginDrag(
          event.target,
          event.currentTarget,
          Number(event.clientX) || 0,
          Number(event.clientY) || 0,
          event.button
        )
      ) {
        event.preventDefault();
      }
    },
    [beginDrag]
  );

  const dialogStyle: CSSProperties = {
    transform: `translate(${offset.x}px, ${offset.y}px)`,
  };

  const dragHandleProps = {
    onPointerDown,
    onMouseDown,
  };

  return { dialogStyle, dragHandleProps, offset };
}
