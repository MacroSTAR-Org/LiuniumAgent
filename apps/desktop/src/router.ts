import { defineComponent } from 'vue'
import { createRouter, createWebHashHistory, type RouteRecordRaw } from 'vue-router'

export const HomeSurfaceRouteSlot = defineComponent({
  name: 'HomeSurfaceRouteSlot',
  render: () => null,
})

export const appRoutes: RouteRecordRaw[] = [
  // Primary user-facing surfaces: Project Workspace Chat + Settings
  {
    path: '/',
    component: () => import('./pages/HomePage.vue'),
    children: [
      {
        path: '',
        name: 'home',
        meta: { homeSurface: 'chat' },
        component: HomeSurfaceRouteSlot,
      },
    ],
  },
  // Trimmed Liunium modules (ProjectBoard, SpatialBoard, Companion) redirect cleanly to home.
  { path: '/board', name: 'board', redirect: '/' },
  { path: '/projects/:projectId', name: 'project-hub', redirect: '/' },
  { path: '/space', name: 'space', redirect: '/' },
  {
    path: '/settings',
    name: 'settings',
    component: () => import('./pages/SettingsPage.vue'),
  },

  // Electron child-window route (preserved for detached editor/terminal/diff panels)
  {
    path: '/panel',
    name: 'detached-panel',
    component: () => import('./pages/DetachedPanelPage.vue'),
  },
  { path: '/pet', name: 'desktop-pet', redirect: '/' },
  { path: '/companion', name: 'companion', redirect: '/' },
  { path: '/companion-center', name: 'companion-center', redirect: '/' },
  { path: '/agent-center', redirect: '/settings' },
  { path: '/workbench', redirect: '/' },
  { path: '/code-editor', redirect: '/' },
  { path: '/snapshots', redirect: '/' },
  { path: '/governance', redirect: '/' },
  { path: '/recovery/:actionId', redirect: '/' },
  { path: '/library', redirect: '/' },
  { path: '/memory', redirect: '/' },
  { path: '/market', redirect: '/' },
  { path: '/market/skills', redirect: '/' },
  { path: '/market/mcp', redirect: '/' },
  { path: '/buddy', redirect: '/' },
  { path: '/debug-studio', redirect: '/' },
]

const router = createRouter({
  history: createWebHashHistory(),
  routes: appRoutes,
})

export default router
