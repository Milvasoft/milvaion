package config

import (
	"os"
	"path/filepath"
	"runtime"
	"testing"
)

// MLV-SDK-05: an existing config file readable by others is tightened when it is saved.
func TestSaveTightensAnExistingFile(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("file modes are not POSIX permissions on Windows")
	}

	p := filepath.Join(t.TempDir(), "config.yaml")
	if err := os.WriteFile(p, []byte("url: x\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	t.Setenv(EnvConfig, p)

	if _, err := Save(Config{}); err != nil {
		t.Fatal(err)
	}

	info, err := os.Stat(p)
	if err != nil {
		t.Fatal(err)
	}
	if mode := info.Mode().Perm(); mode != 0o600 {
		t.Fatalf("mode = %o, want 600", mode)
	}
}
