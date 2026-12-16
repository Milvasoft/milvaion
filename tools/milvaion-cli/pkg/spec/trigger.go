package spec

import (
	"fmt"
	"sort"
	"strings"
)

// TriggerKinds are the kinds of workflow triggers, in the order of the API's enum.
var TriggerKinds = []string{"Webhook", "Flow", "Polling", "Email", "Queue", "File", "Form", "Chat", "Endpoint", "Database", "WebSocket"}

// SecretScheme marks a reference to a project secret in a trigger's config. Files never hold secret values:
// a field that names a secret is written `secret://name`, and apply sends the name.
const SecretScheme = "secret://"

const defaultTriggerKind = "Webhook"

// isSecretField says whether a config property names a project secret: connectionSecret, passwordSecret and
// the like.
func isSecretField(name string) bool {
	return len(name) > len("Secret") && strings.HasSuffix(name, "Secret")
}

// secretMaps are config properties whose every value names a project secret.
var secretMaps = map[string]bool{"secretHeaders": true}

// TriggerConfigToAPI turns the config of a file into what the API takes: every `secret://name` becomes name.
// A secret field holding anything but a reference is an error, so a value never reaches a file by mistake.
func TriggerConfigToAPI(config any) (any, error) {
	return mapSecrets(config, "config", func(path, value string) (string, error) {
		if !strings.HasPrefix(value, SecretScheme) {
			return "", fmt.Errorf("%s must name a project secret as %sname, not hold a value", path, SecretScheme)
		}
		name := strings.TrimSpace(strings.TrimPrefix(value, SecretScheme))
		if name == "" {
			return "", fmt.Errorf("%s names no secret", path)
		}
		return name, nil
	})
}

// TriggerConfigFromAPI turns the config the API returns into the form of a file: every secret name becomes
// `secret://name`.
func TriggerConfigFromAPI(config any) any {
	out, _ := mapSecrets(config, "config", func(_, value string) (string, error) {
		if value == "" || strings.HasPrefix(value, SecretScheme) {
			return value, nil
		}
		return SecretScheme + value, nil
	})
	return out
}

func mapSecrets(v any, path string, convert func(path, value string) (string, error)) (any, error) {
	switch t := v.(type) {
	case map[string]any:
		keys := make([]string, 0, len(t))
		for k := range t {
			keys = append(keys, k)
		}
		sort.Strings(keys)
		out := make(map[string]any, len(t))
		for _, k := range keys {
			x := t[k]
			p := path + "." + k
			switch {
			case secretMaps[k]:
				m, ok := x.(map[string]any)
				if !ok && x != nil {
					return nil, fmt.Errorf("%s must be a map of header names to secrets", p)
				}
				conv := make(map[string]any, len(m))
				for name, value := range m {
					s, ok := value.(string)
					if !ok {
						return nil, fmt.Errorf("%s.%s must name a secret", p, name)
					}
					c, err := convert(p+"."+name, s)
					if err != nil {
						return nil, err
					}
					conv[name] = c
				}
				if x == nil {
					out[k] = nil
				} else {
					out[k] = conv
				}
			case isSecretField(k):
				if s, ok := x.(string); ok && s != "" {
					c, err := convert(p, s)
					if err != nil {
						return nil, err
					}
					out[k] = c
				} else {
					out[k] = x
				}
			default:
				c, err := mapSecrets(x, p, convert)
				if err != nil {
					return nil, err
				}
				out[k] = c
			}
		}
		return out, nil
	case []any:
		out := make([]any, len(t))
		for i, x := range t {
			c, err := mapSecrets(x, fmt.Sprintf("%s[%d]", path, i), convert)
			if err != nil {
				return nil, err
			}
			out[i] = c
		}
		return out, nil
	}
	return v, nil
}
