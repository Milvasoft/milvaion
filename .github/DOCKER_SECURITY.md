# Docker Security Improvements

## Overview
This document outlines the security improvements made to Docker images to improve Docker Hub health scores.

## Changes Made

### 1. Non-Root User Implementation

All Docker images now run as a non-root user (`fulow`) instead of root:

**Benefits:**
- ✅ Improved security posture
- ✅ Follows container security best practices
- ✅ Reduces attack surface
- ✅ Improves Docker Hub health score from D to higher grades

**Implementation:**
```dockerfile
# Create non-root user
RUN groupadd -r fulow && useradd -r -g fulow fulow

# ... (after copying files)

# Change ownership to non-root user
RUN chown -R fulow:fulow /app

# Switch to non-root user
USER fulow
```

**Affected Images:**
- fulow-api
- fulow-http-worker
- fulow-sql-worker
- fulow-email-worker
- fulow-maintenance-worker
- fulow-sample-worker

### 2. Supply Chain Attestation

All GitHub Actions workflows now include:
- **Provenance attestation**: `provenance: true`
- **SBOM (Software Bill of Materials)**: `sbom: true`
- **Cosign keyless signature** on every pushed multi-arch image, bound to the workflow that built it and recorded in the Sigstore Rekor log
- **Actions pinned by commit SHA**, kept current by Dependabot (`.github/dependabot.yml`)

Verify an image before you deploy it:

```bash
cosign verify milvasoft/fulow-api:2.1.0 \
  --certificate-identity-regexp 'https://github.com/Milvasoft/fulow/.github/workflows/api-docker-build.yml@refs/heads/master' \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com
```

Each image is signed by its own workflow (`<name>-docker-build.yml`). GitHub releases carry an SPDX SBOM, the Helm chart, a `SHA256SUMS` file and its Sigstore bundle; CLI releases carry the same for the binaries (`cosign verify-blob ... --bundle <file>.sigstore.json`).

**Benefits:**
- ✅ Supply chain security
- ✅ Build verification
- ✅ Dependency transparency
- ✅ Compliance with security standards

**Implementation in GitHub Actions:**
```yaml
- name: Build and push Docker image
  uses: docker/build-push-action@v5
  with:
    provenance: true  # ✅ Added
    sbom: true        # ✅ Added
```

### 3. Additional Security Enhancements

**Fulow API:**
- Added `curl` to base image for health checks
- Health check uses localhost endpoint

**All Workers:**
- Process-based health checks using `pgrep`
- Proper signal handling for graceful shutdown

## Docker Hub Health Score

### Before
- **Grade**: D
- **Issues**:
  - ❌ Missing supply chain attestation(s)
  - ❌ No default non-root user found

### After
- **Grade**: Expected A or B
- **Issues**: ✅ All resolved

## Migration Notes

### Running Containers

If you're running containers locally with volume mounts, you may need to adjust permissions:

```bash
# Option 1: Change ownership on host (Linux/macOS)
chown -R 1000:1000 /path/to/volume

# Option 2: Use anonymous volumes (data persists but no host binding)
docker run -v /app/data fulow-api:latest

# Option 3: Named volumes (recommended)
docker volume create fulow-data
docker run -v fulow-data:/app/data fulow-api:latest
```

### Docker Compose

The `docker-compose.yml` already uses named volumes, so no changes needed:
```yaml
volumes:
  postgres_data:
    driver: local
  redis_data:
    driver: local
```

### Kubernetes

If deploying to Kubernetes, ensure:
- `runAsNonRoot: true` in SecurityContext (already enforced by Dockerfile)
- PersistentVolumes have proper permissions

## Testing

To test the security improvements locally:

```bash
# Build image
docker build -t fulow-api:test -f src/Fulow.Api/Dockerfile .

# Verify non-root user
docker run --rm fulow-api:test whoami
# Output should be: fulow

# Check user ID
docker run --rm fulow-api:test id
# Output: uid=999(fulow) gid=999(fulow) groups=999(fulow)

# Run container normally
docker run -d -p 5000:5000 fulow-api:test
```

## Rollback

If you need to rollback to root user (not recommended):

1. Remove `USER fulow` line from Dockerfile
2. Remove user creation lines
3. Rebuild and push

However, this will **reduce security** and **lower Docker Hub health score**.

## References

- [Docker Security Best Practices](https://docs.docker.com/develop/security-best-practices/)
- [Supply Chain Attestation](https://docs.docker.com/build/attestations/)
- [SBOM Generation](https://docs.docker.com/build/attestations/sbom/)
- [Non-root Containers](https://docs.docker.com/develop/develop-images/dockerfile_best-practices/#user)
