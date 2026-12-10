// Copyright (c) 2023-2025 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

package observability

import (
	"regexp"
	"testing"
)

// keyPattern is the normative attribute-key syntax from the Extend Observability Standard.
var keyPattern = regexp.MustCompile(`^[a-z][a-z0-9_]*(\.[a-z0-9_]+)+$`)

// TestRegistryKeySyntax guards against a stray capital or a bare key slipping into the registry
// unvalidated.
func TestRegistryKeySyntax(t *testing.T) {
	for _, key := range Registry {
		if !keyPattern.MatchString(key) {
			t.Errorf("attribute key %q does not match %s", key, keyPattern)
		}
	}
}

// TestRegistryKeysUnique guards against the same key being defined in two places, so call sites
// drift between two constants for one attribute.
func TestRegistryKeysUnique(t *testing.T) {
	seen := make(map[string]int, len(Registry))
	for _, key := range Registry {
		seen[key]++
	}
	for key, n := range seen {
		if n > 1 {
			t.Errorf("attribute key %q is defined %d times; keys must have exactly one definition site", key, n)
		}
	}
}

// TestRegistryAvoidsReservedLabels fails the build rather than letting the platform silently
// overwrite an attribute the app thought it set.
func TestRegistryAvoidsReservedLabels(t *testing.T) {
	reserved := make(map[string]struct{}, len(ReservedPlatformLabels))
	for _, label := range ReservedPlatformLabels {
		reserved[label] = struct{}{}
	}
	for _, key := range Registry {
		if _, bad := reserved[key]; bad {
			t.Errorf("attribute key %q collides with a reserved Extend platform label", key)
		}
	}
}
