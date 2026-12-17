package cmd

import (
	"bytes"
	"strings"
	"testing"
)

func TestSafeWriterEscapesTerminalControls(t *testing.T) {
	var buf bytes.Buffer
	w := newSafeWriter(&buf)

	input := "job \x1b[2J\x1b]0;owned\x07 name\r\nnext\tline \u009b31m caf\u00e9\n"
	n, err := w.Write([]byte(input))
	if err != nil || n != len(input) {
		t.Fatalf("Write = %d, %v; want %d, nil", n, err, len(input))
	}

	got := buf.String()
	if strings.ContainsAny(got, "\x1b\x07\r\u009b") {
		t.Fatalf("control characters reached the terminal: %q", got)
	}
	for _, want := range []string{`\x1b[2J`, `\x07`, `\x0d`, "next\tline", "café\n", `\u009b`} {
		if !strings.Contains(got, want) {
			t.Errorf("output %q does not contain %q", got, want)
		}
	}
}
