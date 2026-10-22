import '@testing-library/jest-dom/vitest'
import { afterEach } from 'vitest'
import { serverStateCache } from './serverStateCache'

afterEach(() => serverStateCache.clear())
