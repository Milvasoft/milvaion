package cmd

import (
	"fmt"
	"io"
)

// safeWriter escapes terminal control characters in what the CLI prints. Job names, logs, exceptions and results come
// from the server and from job authors; written raw, an escape sequence in them could rewrite the terminal, change its
// title or hide lines (MLV-SDK-06). Newlines and tabs pass through; other C0 controls, DEL and C1 controls are written
// as \xNN.
type safeWriter struct {
	w io.Writer
}

func newSafeWriter(w io.Writer) io.Writer {
	if w == nil {
		return nil
	}
	if _, ok := w.(*safeWriter); ok {
		return w
	}
	return &safeWriter{w: w}
}

func (s *safeWriter) Write(p []byte) (int, error) {
	out := make([]byte, 0, len(p))
	for i := 0; i < len(p); i++ {
		b := p[i]
		switch {
		case b == '\n' || b == '\t':
			out = append(out, b)
		case b < 0x20 || b == 0x7f:
			out = append(out, fmt.Sprintf(`\x%02x`, b)...)
		case b == 0xc2 && i+1 < len(p) && p[i+1] >= 0x80 && p[i+1] <= 0x9f:
			// C1 control character (U+0080..U+009F) in UTF-8
			out = append(out, fmt.Sprintf(`\u%04x`, p[i+1])...)
			i++
		default:
			out = append(out, b)
		}
	}
	if _, err := s.w.Write(out); err != nil {
		return 0, err
	}
	return len(p), nil
}
