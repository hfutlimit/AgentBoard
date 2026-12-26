import { createRouter, createWebHistory } from 'vue-router'
import { legacyRoutes } from './legacyRoutes'
import { profile } from './api'

const workspace = () => import('./workspace/WorkspaceView.vue')
const features = () => import('./features/FeaturesView.vue')
const home = () => import('./home/HomeView.vue')
export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/login', component: () => import('./LoginView.vue') },
    { path: '/', component: home },
    { path: '/projects', component: home },
    ...['epics', 'stories', 'tasks', 'bugs', 'dashboard'].map((name) => ({
      path: '/' + name,
      component: home
    })),
    ...['documents', 'proposals'].map((section) => ({
      path: '/project/:id(\\d+)/' + section + '/:entityId(\\d+)?',
      component: features,
      meta: { section }
    })),
    { path: '/project/:id(\\d+)/:section?/:entityId?', component: workspace },
    ...['epic', 'story', 'task', 'sprint'].map((kind) => ({
      path: '/' + kind + '/:id(\\d+)',
      component: workspace
    })),
    ...['documents', 'proposals', 'agents', 'notifications', 'admin', 'settings'].map(
      (section) => ({
        path: '/' + section + (['documents', 'proposals'].includes(section) ? '/:id?' : ''),
        component: features,
        meta: { section }
      })
    ),
    {
      path: '/admin/:view(dashboard|stats|projects|users|audit)',
      component: features,
      meta: { section: 'admin' }
    },
    ...legacyRoutes,
    { path: '/operations', component: () => import('./operations/OperationsView.vue') },
    { path: '/:pathMatch(.*)*', component: () => import('./NotFound.vue') }
  ],
  scrollBehavior: (to, from, saved) => saved || (to.path === from.path ? false : { top: 0 })
})

router.beforeEach((to) => {
  if (to.path !== '/login' && !localStorage.getItem('agentboard_token'))
    return { path: '/login', query: { next: to.fullPath } }
  if (to.path === '/login' && profile.value) return '/'
})
