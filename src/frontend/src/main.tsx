import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import App from './App'
import { loadMapTileConfiguration, MapTileConfigurationContext } from './mapTileConfiguration'
import './styles.css'

const root = createRoot(document.getElementById('root')!)
void loadMapTileConfiguration().then(mapTiles => {
  root.render(
    <StrictMode>
      <MapTileConfigurationContext.Provider value={mapTiles}>
        <App />
      </MapTileConfigurationContext.Provider>
    </StrictMode>,
  )
})
