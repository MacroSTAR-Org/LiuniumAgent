<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { Activity, RefreshCw, RotateCcw, ShieldAlert, CheckCircle2, AlertTriangle } from '@lucide/vue'
import { UiBadge, UiButton } from '@/components/ui'
import type { ModelHealthEntryDto, ModelHealthSnapshotDto } from '@/api'

const { t } = useI18n()

const props = defineProps<{
  health: ModelHealthSnapshotDto | null
  loading: boolean
  busy: boolean
  canAccessBackend: boolean
}>()

const emit = defineEmits<{
  refresh: []
  reset: [target?: { provider_instance_id?: string; model?: string }]
}>()

const entries = computed<ModelHealthEntryDto[]>(() => props.health?.entries ?? [])
const failovers = computed(() => props.health?.recent_failovers ?? [])
const coolingCount = computed(() => entries.value.filter((e) => e.is_cooling || e.status === 'cooling').length)
const degradedCount = computed(() => entries.value.filter((e) => !e.is_cooling && e.status === 'degraded').length)
const healthyCount = computed(() => entries.value.filter((e) => !e.is_cooling && e.status === 'healthy').length)

function badgeVariant(entry: ModelHealthEntryDto): 'default' | 'secondary' | 'destructive' | 'outline' {
  if (entry.is_cooling || entry.status === 'cooling') return 'destructive'
  if (entry.status === 'degraded') return 'outline'
  return 'default'
}

function statusText(entry: ModelHealthEntryDto): string {
  if (entry.is_cooling || entry.status === 'cooling') return t('settings.healthPanel.coolingTtl', { seconds: Math.max(0, Math.round(entry.remaining_cooldown_seconds)) })
  if (entry.status === 'degraded') return t('settings.healthPanel.degraded')
  return t('settings.healthPanel.healthy')
}
</script>

<template>
  <section
    v-if="canAccessBackend"
    class="model-health-panel"
    data-testid="model-health-panel"
    :aria-label="t('settings.healthPanel.title')"
  >
    <div class="mhp-head">
      <div class="mhp-title-group">
        <Activity :size="15" aria-hidden="true" />
        <strong>{{ t('settings.healthPanel.title') }}</strong>
        <UiBadge variant="default" class="mhp-pill">
          <CheckCircle2 :size="11" />
          {{ t('settings.healthPanel.countHealthy', { count: healthyCount }) }}
        </UiBadge>
        <UiBadge v-if="degradedCount > 0" variant="outline" class="mhp-pill">
          <AlertTriangle :size="11" />
          {{ t('settings.healthPanel.countDegraded', { count: degradedCount }) }}
        </UiBadge>
        <UiBadge v-if="coolingCount > 0" variant="destructive" class="mhp-pill">
          <ShieldAlert :size="11" />
          {{ t('settings.healthPanel.countCooling', { count: coolingCount }) }}
        </UiBadge>
      </div>
      <div class="mhp-actions">
        <UiButton
          variant="outline"
          size="sm"
          :disabled="loading || busy"
          data-testid="model-health-refresh"
          @click="emit('refresh')"
        >
          <RefreshCw :size="13" />
          <span>{{ t('settings.healthPanel.refresh') }}</span>
        </UiButton>
        <UiButton
          variant="outline"
          size="sm"
          :disabled="loading || busy || (coolingCount === 0 && degradedCount === 0)"
          data-testid="model-health-reset-all"
          @click="emit('reset')"
        >
          <RotateCcw :size="13" />
          <span>{{ t('settings.healthPanel.resetAll') }}</span>
        </UiButton>
      </div>
    </div>

    <div v-if="entries.length === 0" class="mhp-empty">
      <span>{{ t('settings.healthPanel.empty') }}</span>
    </div>

    <div v-else class="mhp-table-wrap">
      <table class="mhp-table">
        <thead>
          <tr>
            <th>{{ t('settings.healthPanel.colProvider') }}</th>
            <th>{{ t('settings.healthPanel.colModel') }}</th>
            <th>{{ t('settings.healthPanel.colProtocol') }}</th>
            <th>{{ t('settings.healthPanel.colStatus') }}</th>
            <th>{{ t('settings.healthPanel.colFailures') }}</th>
            <th>{{ t('settings.healthPanel.colCooldown') }}</th>
            <th>{{ t('settings.healthPanel.colReason') }}</th>
            <th></th>
          </tr>
        </thead>
        <tbody>
          <tr
            v-for="entry in entries"
            :key="`${entry.provider_instance_id}:${entry.model}`"
            :class="{ 'is-cooling': entry.is_cooling || entry.status === 'cooling' }"
            :data-testid="`model-health-row-${entry.model}`"
          >
            <td><strong>{{ entry.provider_display_name || entry.provider_instance_id }}</strong></td>
            <td class="mhp-mono">{{ entry.model }}</td>
            <td><UiBadge variant="secondary">{{ entry.protocol || 'auto' }}</UiBadge></td>
            <td><UiBadge :variant="badgeVariant(entry)">{{ statusText(entry) }}</UiBadge></td>
            <td class="mhp-mono">{{ entry.consecutive_failures }} / {{ entry.failure_threshold }}</td>
            <td class="mhp-mono">{{ entry.is_cooling ? `${Math.max(0, Math.round(entry.remaining_cooldown_seconds))}s` : '—' }}</td>
            <td class="mhp-error">{{ [entry.last_category, entry.last_error].filter(Boolean).join(': ') || '—' }}</td>
            <td class="mhp-row-action">
              <UiButton
                v-if="entry.is_cooling || entry.consecutive_failures > 0"
                variant="ghost"
                size="sm"
                :disabled="busy"
                @click="emit('reset', { provider_instance_id: entry.provider_instance_id, model: entry.model })"
              >
                <RotateCcw :size="12" />
                <span>{{ t('settings.healthPanel.reset') }}</span>
              </UiButton>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <div v-if="failovers.length > 0" class="mhp-failovers">
      <div class="mhp-failovers-title">{{ t('settings.healthPanel.recentFailovers', { count: failovers.length }) }}</div>
      <div v-for="evt in failovers.slice(0, 6)" :key="evt.call_id" class="mhp-failover-row">
        <UiBadge variant="outline">{{ evt.purpose }}</UiBadge>
        <span class="mhp-mono">{{ evt.model || evt.provider_instance_id || 'primary' }}</span>
        <span v-if="evt.fallback_model" class="mhp-arrow">→</span>
        <span v-if="evt.fallback_model" class="mhp-mono">{{ evt.fallback_model }}</span>
        <span class="mhp-failover-reason">{{ [evt.category, evt.reason].filter(Boolean).join(' · ') || evt.status }}</span>
      </div>
    </div>
  </section>
</template>

<style scoped>
.model-health-panel {
  border: 1px solid color-mix(in srgb, var(--border-color, #333) 85%, transparent);
  border-radius: 12px;
  padding: 12px 14px;
  margin-bottom: 14px;
  background: color-mix(in srgb, var(--surface-card, #181a20) 92%, transparent);
  display: flex;
  flex-direction: column;
  gap: 10px;
}
.mhp-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  flex-wrap: wrap;
}
.mhp-title-group {
  display: flex;
  align-items: center;
  gap: 8px;
  flex-wrap: wrap;
  font-size: 13px;
}
.mhp-pill {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-size: 11px;
}
.mhp-actions {
  display: flex;
  align-items: center;
  gap: 6px;
}
.mhp-empty {
  font-size: 12px;
  opacity: 0.72;
  padding: 4px 2px;
}
.mhp-table-wrap {
  overflow-x: auto;
}
.mhp-table {
  width: 100%;
  border-collapse: collapse;
  font-size: 12px;
}
.mhp-table th,
.mhp-table td {
  text-align: left;
  padding: 6px 8px;
  border-bottom: 1px solid color-mix(in srgb, var(--border-color, #333) 55%, transparent);
  vertical-align: middle;
}
.mhp-table tr.is-cooling td {
  background: color-mix(in srgb, #ef4444 10%, transparent);
}
.mhp-mono {
  font-family: var(--font-mono, monospace);
  font-size: 11.5px;
}
.mhp-error {
  max-width: 280px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  opacity: 0.85;
}
.mhp-row-action {
  text-align: right;
  white-space: nowrap;
}
.mhp-failovers {
  border-top: 1px solid color-mix(in srgb, var(--border-color, #333) 55%, transparent);
  padding-top: 8px;
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.mhp-failovers-title {
  font-size: 11.5px;
  font-weight: 600;
  opacity: 0.8;
}
.mhp-failover-row {
  display: flex;
  align-items: center;
  gap: 8px;
  font-size: 11.5px;
  flex-wrap: wrap;
}
.mhp-arrow {
  opacity: 0.6;
}
.mhp-failover-reason {
  opacity: 0.78;
}
</style>
