import { describe, expect, it } from "vitest";
import { act, fireEvent, render, screen } from "@testing-library/react";
import { useDraggableDialog } from "../features/shell/useDraggableDialog";

function Demo({ active = true }: { active?: boolean }) {
  const { dialogStyle, dragHandleProps } = useDraggableDialog(active);
  return (
    <div data-testid="dialog" style={dialogStyle}>
      <header data-testid="handle" className="dialog-drag-handle" {...dragHandleProps}>
        Title
        <button type="button">Close</button>
      </header>
    </div>
  );
}

describe("useDraggableDialog", () => {
  it("translates the dialog when dragging the handle", () => {
    render(<Demo />);
    const handle = screen.getByTestId("handle");
    act(() => {
      fireEvent.mouseDown(handle, { button: 0, clientX: 100, clientY: 100 });
      fireEvent.mouseMove(handle, { clientX: 140, clientY: 160 });
    });
    expect(screen.getByTestId("dialog").style.transform).toBe("translate(40px, 60px)");
  });

  it("ignores drags that start on buttons", () => {
    render(<Demo />);
    const button = screen.getByRole("button", { name: "Close" });
    act(() => {
      fireEvent.mouseDown(button, { button: 0, clientX: 10, clientY: 10 });
      fireEvent.mouseMove(button, { clientX: 80, clientY: 80 });
    });
    expect(screen.getByTestId("dialog").style.transform).toBe("translate(0px, 0px)");
  });
});
