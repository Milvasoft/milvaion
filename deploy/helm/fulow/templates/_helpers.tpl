{{/* vim: set filetype=mustache: */}}

{{- define "fulow.name" -}}
{{- default .Chart.Name .Values.nameOverride | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "fulow.fullname" -}}
{{- if .Values.fullnameOverride -}}
{{- .Values.fullnameOverride | trunc 63 | trimSuffix "-" -}}
{{- else -}}
{{- $name := default .Chart.Name .Values.nameOverride -}}
{{- if contains $name .Release.Name -}}
{{- .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- else -}}
{{- printf "%s-%s" .Release.Name $name | trunc 63 | trimSuffix "-" -}}
{{- end -}}
{{- end -}}
{{- end -}}

{{- define "fulow.chart" -}}
{{- printf "%s-%s" .Chart.Name .Chart.Version | replace "+" "_" | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "fulow.labels" -}}
helm.sh/chart: {{ include "fulow.chart" . }}
{{ include "fulow.selectorLabels" . }}
app.kubernetes.io/version: {{ .Chart.AppVersion | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
app.kubernetes.io/part-of: fulow
{{- with .Values.commonLabels }}
{{ toYaml . }}
{{- end }}
{{- end -}}

{{- define "fulow.selectorLabels" -}}
app.kubernetes.io/name: {{ include "fulow.name" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- end -}}

{{- define "fulow.api.fullname" -}}
{{- printf "%s-api" (include "fulow.fullname" .) | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "fulow.api.selectorLabels" -}}
{{ include "fulow.selectorLabels" . }}
app.kubernetes.io/component: api
{{- end -}}

{{- define "fulow.ui.fullname" -}}
{{- printf "%s-ui" (include "fulow.fullname" .) | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{- define "fulow.ui.selectorLabels" -}}
{{ include "fulow.selectorLabels" . }}
app.kubernetes.io/component: ui
{{- end -}}

{{- define "fulow.serviceAccountName" -}}
{{- if .Values.serviceAccount.create -}}
{{- default (include "fulow.fullname" .) .Values.serviceAccount.name -}}
{{- else -}}
{{- default "default" .Values.serviceAccount.name -}}
{{- end -}}
{{- end -}}

{{/*
Image reference. Call with (dict "image" .Values.api.image "root" $ "defaultTag" "...").
*/}}
{{- define "fulow.image" -}}
{{- $repo := .image.repository -}}
{{- with .root.Values.global.imageRegistry -}}
{{- $repo = printf "%s/%s" (trimSuffix "/" .) $repo -}}
{{- end -}}
{{- if .image.digest -}}
{{- printf "%s@%s" $repo .image.digest -}}
{{- else -}}
{{- printf "%s:%s" $repo (toString (default .defaultTag .image.tag)) -}}
{{- end -}}
{{- end -}}

{{/* ---------------------------------------------------------------------------------------------------------
     Secrets
     --------------------------------------------------------------------------------------------------------- */}}

{{/* Name of the Secret the chart creates. */}}
{{- define "fulow.secretName" -}}
{{- include "fulow.fullname" . -}}
{{- end -}}

{{/* Secret holding the JWT key, API key secret and root password. */}}
{{- define "fulow.auth.secretName" -}}
{{- default (include "fulow.secretName" .) .Values.auth.existingSecret -}}
{{- end -}}

{{/*
A value for a key of the chart's Secret: the explicit value, else the one already stored in the cluster (so
generated values survive upgrades), else a new random string. Call with (dict "root" $ "key" "..." "value" "...").
*/}}
{{- define "fulow.secretValue" -}}
{{- if .value -}}
{{- .value -}}
{{- else -}}
{{- $existing := lookup "v1" "Secret" .root.Release.Namespace (include "fulow.secretName" .root) -}}
{{- if and $existing $existing.data (hasKey $existing.data .key) -}}
{{- index $existing.data .key | b64dec -}}
{{- else -}}
{{- randAlphaNum (default 48 .length | int) -}}
{{- end -}}
{{- end -}}
{{- end -}}

{{/* Like fulow.secretValue, but a new value is base64 of 32 random bytes (an AES-256 key). */}}
{{- define "fulow.secretKeyValue" -}}
{{- if .value -}}
{{- .value -}}
{{- else -}}
{{- $existing := lookup "v1" "Secret" .root.Release.Namespace (include "fulow.secretName" .root) -}}
{{- if and $existing $existing.data (hasKey $existing.data .key) -}}
{{- index $existing.data .key | b64dec -}}
{{- else -}}
{{- randBytes 32 -}}
{{- end -}}
{{- end -}}
{{- end -}}

{{/* Fails with every missing connection setting at once, instead of the first one a template happens to hit. */}}
{{- define "fulow.validate" -}}
{{- $missing := list -}}
{{- if and (not .Values.postgresql.enabled) (not .Values.externalDatabase.host) -}}
{{- $missing = append $missing "externalDatabase.host (or postgresql.enabled=true)" -}}
{{- end -}}
{{- if and (not .Values.postgresql.enabled) (not .Values.externalDatabase.existingSecret) (not .Values.externalDatabase.password) -}}
{{- $missing = append $missing "externalDatabase.existingSecret or externalDatabase.password" -}}
{{- end -}}
{{- if not (has (lower (toString .Values.transport)) (list "rabbitmq" "kafka" "postgres")) -}}
{{- fail (printf "transport must be rabbitmq, kafka or postgres, not %q." (toString .Values.transport)) -}}
{{- end -}}
{{- if not (has (lower (toString .Values.coordination)) (list "redis" "postgres")) -}}
{{- fail (printf "coordination must be redis or postgres, not %q." (toString .Values.coordination)) -}}
{{- end -}}
{{- if include "fulow.usesKafka" . -}}
{{- if not .Values.kafka.bootstrapServers -}}
{{- $missing = append $missing "kafka.bootstrapServers" -}}
{{- end -}}
{{- if and (include "fulow.kafka.sasl" .) (not .Values.kafka.existingSecret) (not .Values.kafka.password) -}}
{{- $missing = append $missing "kafka.existingSecret or kafka.password (SASL is on)" -}}
{{- end -}}
{{- else if include "fulow.usesRabbitmq" . -}}
{{- if and (not .Values.rabbitmq.enabled) (not .Values.externalRabbitmq.host) -}}
{{- $missing = append $missing "externalRabbitmq.host (or rabbitmq.enabled=true)" -}}
{{- end -}}
{{- if and (not .Values.rabbitmq.enabled) (not .Values.externalRabbitmq.existingSecret) (not .Values.externalRabbitmq.password) -}}
{{- $missing = append $missing "externalRabbitmq.existingSecret or externalRabbitmq.password" -}}
{{- end -}}
{{- end -}}
{{- if and (include "fulow.usesRedis" .) (not .Values.redis.enabled) (not .Values.externalRedis.host) -}}
{{- $missing = append $missing "externalRedis.host (or redis.enabled=true)" -}}
{{- end -}}
{{- if and (include "fulow.usesGateway" .) (include "fulow.anyWorker" .) (not .Values.workerGateway.existingSecret) (not .Values.workerGateway.apiKey) -}}
{{- $missing = append $missing "workerGateway.existingSecret or workerGateway.apiKey (the built-in workers connect over HTTP; create the key in the dashboard first)" -}}
{{- end -}}
{{- if $missing -}}
{{- fail (printf "\n\nFulow needs PostgreSQL, a message transport (RabbitMQ, Kafka or PostgreSQL) and, unless transport and coordination are postgres, Redis. Set:\n  - %s\n\nFor a quick evaluation install, enable the bundled ones: --set postgresql.enabled=true,rabbitmq.enabled=true,redis.enabled=true\nThey are single pods without backups; see the chart README before using them in production.\n" (join "\n  - " $missing)) -}}
{{- end -}}
{{- end -}}

{{/* ---------------------------------------------------------------------------------------------------------
     PostgreSQL
     --------------------------------------------------------------------------------------------------------- */}}

{{- define "fulow.database.host" -}}
{{- if .Values.postgresql.enabled -}}
{{- printf "%s-postgresql" .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- else -}}
{{- required "Set externalDatabase.host, or postgresql.enabled=true for an evaluation install." .Values.externalDatabase.host -}}
{{- end -}}
{{- end -}}

{{- define "fulow.database.port" -}}
{{- if .Values.postgresql.enabled -}}5432{{- else -}}{{- .Values.externalDatabase.port -}}{{- end -}}
{{- end -}}

{{- define "fulow.database.name" -}}
{{- if .Values.postgresql.enabled -}}{{- .Values.postgresql.auth.database -}}{{- else -}}{{- .Values.externalDatabase.database -}}{{- end -}}
{{- end -}}

{{- define "fulow.database.username" -}}
{{- if .Values.postgresql.enabled -}}{{- .Values.postgresql.auth.username -}}{{- else -}}{{- .Values.externalDatabase.username -}}{{- end -}}
{{- end -}}

{{- define "fulow.database.secretName" -}}
{{- if .Values.postgresql.enabled -}}
{{- printf "%s-postgresql" .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- else if .Values.externalDatabase.existingSecret -}}
{{- .Values.externalDatabase.existingSecret -}}
{{- else -}}
{{- include "fulow.secretName" . -}}
{{- end -}}
{{- end -}}

{{- define "fulow.database.secretKey" -}}
{{- if .Values.postgresql.enabled -}}password{{- else -}}{{- .Values.externalDatabase.existingSecretPasswordKey -}}{{- end -}}
{{- end -}}

{{/*
Connection string with the password taken from $(FULOW_DB_PASSWORD), which must be declared first.
Call with (dict "root" $ "parameters" "Npgsql settings to append").
*/}}
{{- define "fulow.database.connectionString" -}}
{{- $root := .root -}}
{{- $s := printf "Host=%s;Port=%s;Database=%s;Username=%s;Password=$(FULOW_DB_PASSWORD)" (include "fulow.database.host" $root) (include "fulow.database.port" $root) (include "fulow.database.name" $root) (include "fulow.database.username" $root) -}}
{{- with .parameters -}}
{{- $s = printf "%s;%s" $s (trimPrefix ";" .) -}}
{{- end -}}
{{- $s -}}
{{- end -}}

{{/* ---------------------------------------------------------------------------------------------------------
     RabbitMQ
     --------------------------------------------------------------------------------------------------------- */}}

{{- define "fulow.rabbitmq.host" -}}
{{- if .Values.rabbitmq.enabled -}}
{{- printf "%s-rabbitmq" .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- else -}}
{{- required "Set externalRabbitmq.host, or rabbitmq.enabled=true for an evaluation install." .Values.externalRabbitmq.host -}}
{{- end -}}
{{- end -}}

{{- define "fulow.rabbitmq.port" -}}
{{- if .Values.rabbitmq.enabled -}}5672{{- else -}}{{- .Values.externalRabbitmq.port -}}{{- end -}}
{{- end -}}

{{- define "fulow.rabbitmq.username" -}}
{{- if .Values.rabbitmq.enabled -}}{{- .Values.rabbitmq.auth.username -}}{{- else -}}{{- .Values.externalRabbitmq.username -}}{{- end -}}
{{- end -}}

{{- define "fulow.rabbitmq.virtualHost" -}}
{{- if .Values.rabbitmq.enabled -}}/{{- else -}}{{- .Values.externalRabbitmq.virtualHost -}}{{- end -}}
{{- end -}}

{{- define "fulow.rabbitmq.secretName" -}}
{{- if .Values.rabbitmq.enabled -}}
{{- printf "%s-rabbitmq" .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- else if .Values.externalRabbitmq.existingSecret -}}
{{- .Values.externalRabbitmq.existingSecret -}}
{{- else -}}
{{- include "fulow.secretName" . -}}
{{- end -}}
{{- end -}}

{{- define "fulow.rabbitmq.secretKey" -}}
{{- if .Values.rabbitmq.enabled -}}password{{- else -}}{{- .Values.externalRabbitmq.existingSecretPasswordKey -}}{{- end -}}
{{- end -}}

{{/* ---------------------------------------------------------------------------------------------------------
     Redis
     --------------------------------------------------------------------------------------------------------- */}}

{{- define "fulow.redis.host" -}}
{{- if .Values.redis.enabled -}}
{{- printf "%s-redis" .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- else -}}
{{- required "Set externalRedis.host, or redis.enabled=true for an evaluation install." .Values.externalRedis.host -}}
{{- end -}}
{{- end -}}

{{- define "fulow.redis.port" -}}
{{- if .Values.redis.enabled -}}6379{{- else -}}{{- .Values.externalRedis.port -}}{{- end -}}
{{- end -}}

{{- define "fulow.redis.database" -}}
{{- if .Values.redis.enabled -}}0{{- else -}}{{- .Values.externalRedis.database -}}{{- end -}}
{{- end -}}

{{/* "true" when Redis needs a password. */}}
{{- define "fulow.redis.authEnabled" -}}
{{- if .Values.redis.enabled -}}
{{- if .Values.redis.auth.enabled -}}true{{- end -}}
{{- else if or .Values.externalRedis.password .Values.externalRedis.existingSecret -}}true{{- end -}}
{{- end -}}

{{- define "fulow.redis.secretName" -}}
{{- if .Values.redis.enabled -}}
{{- printf "%s-redis" .Release.Name | trunc 63 | trimSuffix "-" -}}
{{- else if .Values.externalRedis.existingSecret -}}
{{- .Values.externalRedis.existingSecret -}}
{{- else -}}
{{- include "fulow.secretName" . -}}
{{- end -}}
{{- end -}}

{{- define "fulow.redis.secretKey" -}}
{{- if .Values.redis.enabled -}}password{{- else -}}{{- .Values.externalRedis.existingSecretPasswordKey -}}{{- end -}}
{{- end -}}

{{/* ---------------------------------------------------------------------------------------------------------
     Shared environment
     --------------------------------------------------------------------------------------------------------- */}}

{{/* Password variables that other variables expand with $(NAME). They must come first in the env list. */}}
{{- define "fulow.env.passwords" -}}
{{- if include "fulow.usesKafka" . }}
{{- if include "fulow.kafka.sasl" . }}
- name: FULOW_KAFKA_PASSWORD
  valueFrom:
    secretKeyRef:
      name: {{ default (include "fulow.secretName" .) .Values.kafka.existingSecret }}
      key: {{ .Values.kafka.existingSecretPasswordKey }}
{{- end }}
{{- else if include "fulow.usesRabbitmq" . }}
- name: FULOW_RABBITMQ_PASSWORD
  valueFrom:
    secretKeyRef:
      name: {{ include "fulow.rabbitmq.secretName" . }}
      key: {{ include "fulow.rabbitmq.secretKey" . }}
{{- end }}
{{- if and (include "fulow.usesRedis" .) (include "fulow.redis.authEnabled" .) }}
- name: FULOW_REDIS_PASSWORD
  valueFrom:
    secretKeyRef:
      name: {{ include "fulow.redis.secretName" . }}
      key: {{ include "fulow.redis.secretKey" . }}
{{- end }}
{{- end -}}

{{/* ---------------------------------------------------------------------------------------------------------
     Message transport
     --------------------------------------------------------------------------------------------------------- */}}

{{/* Non-empty when the release runs on Kafka. */}}
{{- define "fulow.usesKafka" -}}
{{- if eq (lower (toString .Values.transport)) "kafka" -}}true{{- end -}}
{{- end -}}

{{/* Non-empty when the release runs on RabbitMQ. */}}
{{- define "fulow.usesRabbitmq" -}}
{{- if eq (lower (toString .Values.transport)) "rabbitmq" -}}true{{- end -}}
{{- end -}}

{{/* Non-empty when the queue is in PostgreSQL and the workers connect to the API's gateway. */}}
{{- define "fulow.usesGateway" -}}
{{- if eq (lower (toString .Values.transport)) "postgres" -}}true{{- end -}}
{{- end -}}

{{/* Non-empty when the API keeps its coordination state in Redis. */}}
{{- define "fulow.api.usesRedis" -}}
{{- if eq (lower (toString .Values.coordination)) "redis" -}}true{{- end -}}
{{- end -}}

{{/* Non-empty when a built-in worker is enabled. */}}
{{- define "fulow.anyWorker" -}}
{{- range $k, $w := .Values.workers }}{{ if $w.enabled }}true{{ end }}{{ end -}}
{{- end -}}

{{/* Non-empty when anything in the release needs Redis: the API, or workers on RabbitMQ or Kafka. */}}
{{- define "fulow.usesRedis" -}}
{{- if or (include "fulow.api.usesRedis" .) (and (not (include "fulow.usesGateway" .)) (include "fulow.anyWorker" .)) -}}true{{- end -}}
{{- end -}}

{{/* Address of the API inside the cluster, with the base path, for the workers' gateway connection. */}}
{{- define "fulow.api.internalUrl" -}}
{{- $base := "" -}}
{{- with .Values.config -}}{{- with .FulowConfig -}}{{- with .BasePath -}}{{- $base = printf "/%s" (trimAll "/" .) -}}{{- end -}}{{- end -}}{{- end -}}
{{- printf "http://%s:%v%s" (include "fulow.api.fullname" .) .Values.api.service.port $base -}}
{{- end -}}

{{/* Non-empty when the Kafka connection uses SASL. */}}
{{- define "fulow.kafka.sasl" -}}
{{- if has (toString .Values.kafka.securityProtocol) (list "SaslPlaintext" "SaslSsl") -}}true{{- end -}}
{{- end -}}

{{/* Broker connection variables, for the API (prefix FulowConfig) or a worker (prefix Worker). */}}
{{- define "fulow.env.transport" -}}
{{- $root := .root -}}
{{- $p := .prefix -}}
{{- if include "fulow.usesGateway" $root }}
{{- if eq $p "Worker" }}
- name: FULOW_WORKER_API_KEY
  valueFrom:
    secretKeyRef:
      name: {{ default (include "fulow.secretName" $root) $root.Values.workerGateway.existingSecret }}
      key: {{ $root.Values.workerGateway.existingSecretKey }}
- name: Worker__Transport__Type
  value: "Http"
- name: Worker__Http__BaseUrl
  value: {{ include "fulow.api.internalUrl" $root | quote }}
- name: Worker__Http__ApiKey
  value: "$(FULOW_WORKER_API_KEY)"
{{- else }}
- name: FulowConfig__Transport__Type
  value: "Postgres"
{{- end }}
{{- else if include "fulow.usesKafka" $root }}
- name: {{ $p }}__Transport__Type
  value: "Kafka"
- name: {{ $p }}__Kafka__BootstrapServers
  value: {{ $root.Values.kafka.bootstrapServers | quote }}
- name: {{ $p }}__Kafka__SecurityProtocol
  value: {{ $root.Values.kafka.securityProtocol | quote }}
{{- if include "fulow.kafka.sasl" $root }}
- name: {{ $p }}__Kafka__SaslMechanism
  value: {{ $root.Values.kafka.saslMechanism | quote }}
- name: {{ $p }}__Kafka__SaslUsername
  value: {{ $root.Values.kafka.username | quote }}
- name: {{ $p }}__Kafka__SaslPassword
  value: "$(FULOW_KAFKA_PASSWORD)"
{{- end }}
{{- with $root.Values.kafka.sslCaLocation }}
- name: {{ $p }}__Kafka__SslCaLocation
  value: {{ . | quote }}
{{- end }}
- name: {{ $p }}__Kafka__TopicPrefix
  value: {{ $root.Values.kafka.topicPrefix | quote }}
- name: {{ $p }}__Kafka__AutoCreateTopics
  value: {{ $root.Values.kafka.autoCreateTopics | toString | quote }}
- name: {{ $p }}__Kafka__NumPartitions
  value: {{ $root.Values.kafka.numPartitions | toString | quote }}
- name: {{ $p }}__Kafka__ReplicationFactor
  value: {{ $root.Values.kafka.replicationFactor | toString | quote }}
{{- if eq $p "Worker" }}
- name: Worker__Kafka__MaxInFlightPerPartition
  value: {{ $root.Values.kafka.maxInFlightPerPartition | toString | quote }}
{{- end }}
{{- else }}
- name: {{ $p }}__RabbitMQ__Host
  value: {{ include "fulow.rabbitmq.host" $root | quote }}
- name: {{ $p }}__RabbitMQ__Port
  value: {{ include "fulow.rabbitmq.port" $root | quote }}
- name: {{ $p }}__RabbitMQ__Username
  value: {{ include "fulow.rabbitmq.username" $root | quote }}
- name: {{ $p }}__RabbitMQ__Password
  value: "$(FULOW_RABBITMQ_PASSWORD)"
- name: {{ $p }}__RabbitMQ__VirtualHost
  value: {{ include "fulow.rabbitmq.virtualHost" $root | quote }}
{{- end }}
{{- end -}}

{{/* host:port list the API waits for at startup: PostgreSQL, the broker (RabbitMQ or the first Kafka bootstrap
     server) and Redis, as far as the API uses them. */}}
{{- define "fulow.api.waitTargets" -}}
{{- $targets := list (printf "%s:%s" (include "fulow.database.host" .) (include "fulow.database.port" .)) -}}
{{- if include "fulow.usesKafka" . -}}
{{- $targets = append $targets (trim (first (splitList "," .Values.kafka.bootstrapServers))) -}}
{{- else if include "fulow.usesRabbitmq" . -}}
{{- $targets = append $targets (printf "%s:%s" (include "fulow.rabbitmq.host" .) (include "fulow.rabbitmq.port" .)) -}}
{{- end -}}
{{- if include "fulow.api.usesRedis" . -}}
{{- $targets = append $targets (printf "%s:%s" (include "fulow.redis.host" .) (include "fulow.redis.port" .)) -}}
{{- end -}}
{{- join " " $targets -}}
{{- end -}}

{{- define "fulow.env.dbPassword" -}}
- name: FULOW_DB_PASSWORD
  valueFrom:
    secretKeyRef:
      name: {{ include "fulow.database.secretName" . }}
      key: {{ include "fulow.database.secretKey" . }}
{{- end -}}

{{/* Redis connection string for StackExchange.Redis, with the password inline when there is one. */}}
{{- define "fulow.redis.connectionString" -}}
{{- $s := printf "%s:%s" (include "fulow.redis.host" .) (include "fulow.redis.port" .) -}}
{{- if include "fulow.redis.authEnabled" . -}}
{{- $s = printf "%s,password=$(FULOW_REDIS_PASSWORD)" $s -}}
{{- end -}}
{{- $s -}}
{{- end -}}

{{/*
Flattens a nested map into ASP.NET Core configuration keys joined with "__".
Call with (dict "prefix" "" "value" $map "out" $dict); the result is written into $dict.
*/}}
{{- define "fulow.flatten" -}}
{{- $prefix := .prefix -}}
{{- $out := .out -}}
{{- if kindIs "map" .value -}}
{{- range $k, $v := .value -}}
{{- $key := ternary $k (printf "%s__%s" $prefix $k) (eq $prefix "") -}}
{{- include "fulow.flatten" (dict "prefix" $key "value" $v "out" $out) -}}
{{- end -}}
{{- else if kindIs "slice" .value -}}
{{- range $i, $v := .value -}}
{{- include "fulow.flatten" (dict "prefix" (printf "%s__%d" $prefix $i) "value" $v "out" $out) -}}
{{- end -}}
{{- else if kindIs "float64" .value -}}
{{- if eq .value (float64 (int64 .value)) -}}
{{- $_ := set $out $prefix (toString (int64 .value)) -}}
{{- else -}}
{{- $_ := set $out $prefix (toString .value) -}}
{{- end -}}
{{- else if kindIs "invalid" .value -}}
{{- $_ := set $out $prefix "" -}}
{{- else -}}
{{- $_ := set $out $prefix (toString .value) -}}
{{- end -}}
{{- end -}}

{{/*
Deep merge where every value in src wins, including false, 0 and "" (sprig's merge functions skip those).
Maps are merged key by key; lists and scalars are replaced. Call with (dict "dst" $map "src" $map).
*/}}
{{- define "fulow.deepMerge" -}}
{{- $dst := .dst -}}
{{- range $k, $v := .src -}}
{{- if and (kindIs "map" $v) (hasKey $dst $k) (kindIs "map" (index $dst $k)) -}}
{{- include "fulow.deepMerge" (dict "dst" (index $dst $k) "src" $v) -}}
{{- else -}}
{{- $_ := set $dst $k $v -}}
{{- end -}}
{{- end -}}
{{- end -}}

{{/* Merged settings for one worker, as YAML: workerDefaults overlaid with the worker's own values. */}}
{{- define "fulow.worker.values" -}}
{{- $merged := deepCopy .root.Values.workerDefaults -}}
{{- include "fulow.deepMerge" (dict "dst" $merged "src" (deepCopy .worker)) -}}
{{- toYaml $merged -}}
{{- end -}}
