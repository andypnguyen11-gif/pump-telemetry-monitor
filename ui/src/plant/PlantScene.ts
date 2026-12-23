import * as THREE from 'three'
import { OrbitControls } from 'three/addons/controls/OrbitControls.js'
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js'
import { approach, idleVisual, type PumpVisual } from './visuals'

/** One pump as the scene needs it: who it is and what to draw for it. */
export interface PlantPump {
  deviceId: string
  name: string
  visual: PumpVisual
}

export interface PlantSceneOptions {
  /** True when the visitor has asked for less motion: no camera sway, no shaking, no flashing. */
  reducedMotion: boolean
  /** Called when a pump is clicked, or with null when the floor is. */
  onSelect: (deviceId: string | null) => void
}

// Distances are in meters, near enough. The pumps stand in a row along x and face the camera along z.
const SPACING = 4.2
const SHAFT_HEIGHT = 1.3
const PLINTH_HEIGHT = 0.35
const CASING_Z = 0.65
const CASING_RADIUS = 0.72
const SUCTION_HEADER = { y: 0.25, z: 2.2 }
const DISCHARGE_HEADER_Y = 3.4
const PIPE_RADIUS = 0.16
const HEADER_RADIUS = 0.2

const RUNNING_SPEED = 14 // radians a second: slow enough for the eye to follow the blades
const PARTICLE_SPEED = 2.4 // meters a second at full flow
const PARTICLES_PER_METER = 1.6

const BACKGROUND = 0x0e1116
const BEACON_COLORS = { warning: 0xffb020, critical: 0xff3b30 } as const
const COOL = new THREE.Color(0x000000)
const HOT = new THREE.Color(0xff4a12)

const OVERVIEW_TARGET = new THREE.Vector3(0, 1.4, 0.5)
const FOCUS_DISTANCE = 6.8
// Where the camera stands, as a direction from the point it looks at: square on for the whole row, and
// round to one side for a single pump, so the bearing housing behind the casing can be seen.
const OVERVIEW_DIRECTION = new THREE.Vector3(0, 0.4, 1).normalize()
const FOCUS_DIRECTION = new THREE.Vector3(0.5, 0.45, 1).normalize()

function alongZ(geometry: THREE.BufferGeometry): THREE.BufferGeometry {
  return geometry.rotateX(Math.PI / 2)
}

/** The parts of one pump that change from frame to frame, and the values they are easing toward. */
interface PumpUnit {
  deviceId: string
  x: number
  group: THREE.Group
  impeller: THREE.Group
  bearing: THREE.MeshStandardMaterial
  bearingLight: THREE.PointLight
  needle: THREE.Mesh
  lamp: THREE.MeshStandardMaterial
  lampLight: THREE.PointLight
  ring: THREE.Mesh
  streams: Stream[]
  visual: PumpVisual
  speed: number
  flow: number
  glow: number
  gaugeAngle: number
}

/** Particles moving along one run of pipe. Phase is how far along the first one is, from 0 to 1. */
interface Stream {
  path: THREE.CurvePath<THREE.Vector3>
  length: number
  particles: THREE.InstancedMesh
  phase: number
}

/**
 * The pump hall. It builds the Three.js objects once and then eases them, every frame, toward the values
 * it was last given. It decides nothing itself: what a reading means is worked out in visuals.ts.
 */
export class PlantScene {
  private readonly renderer: THREE.WebGLRenderer
  private readonly scene = new THREE.Scene()
  private readonly camera = new THREE.PerspectiveCamera(38, 1, 0.1, 120)
  private readonly controls: OrbitControls
  private readonly clock = new THREE.Clock()
  private readonly raycaster = new THREE.Raycaster()
  private readonly resizeObserver: ResizeObserver
  private readonly materials: ReturnType<typeof createMaterials>
  private readonly particleGeometry = new THREE.SphereGeometry(0.06, 10, 8)
  private readonly plant = new THREE.Group()
  private readonly dummy = new THREE.Object3D()

  private units: PumpUnit[] = []
  private hitBoxes: THREE.Mesh[] = []
  private selected: string | null = null
  private overviewDistance = 14
  private focusing = true
  private swayDirection = 1
  private rowHalfWidth = 10
  private lastInteraction = -Infinity
  private pointerDown: { x: number; y: number } | null = null

  private readonly container: HTMLElement
  private readonly options: PlantSceneOptions

  constructor(container: HTMLElement, options: PlantSceneOptions) {
    this.container = container
    this.options = options

    this.renderer = new THREE.WebGLRenderer({ antialias: true })
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2))
    this.renderer.shadowMap.enabled = true
    this.renderer.shadowMap.type = THREE.PCFSoftShadowMap
    this.renderer.toneMapping = THREE.ACESFilmicToneMapping
    container.appendChild(this.renderer.domElement)

    this.materials = createMaterials()
    this.scene.background = new THREE.Color(BACKGROUND)
    this.scene.fog = new THREE.Fog(BACKGROUND, 22, 55)

    // A small studio of soft lights, baked into reflections so the metal has something to reflect.
    const environment = new THREE.PMREMGenerator(this.renderer)
    this.scene.environment = environment.fromScene(new RoomEnvironment(), 0.04).texture
    this.scene.environmentIntensity = 0.55
    environment.dispose()

    this.addLights()
    this.addFloor()
    this.scene.add(this.plant)

    this.camera.position.copy(OVERVIEW_TARGET).addScaledVector(OVERVIEW_DIRECTION, 14)
    this.controls = new OrbitControls(this.camera, this.renderer.domElement)
    this.controls.target.copy(OVERVIEW_TARGET)
    this.controls.enableDamping = true
    this.controls.enablePan = false
    this.controls.minDistance = 4
    this.controls.maxDistance = 36
    // Keeps the camera above the floor and in front of the pumps.
    this.controls.minPolarAngle = 0.5
    this.controls.maxPolarAngle = 1.5
    this.controls.minAzimuthAngle = -1.2
    this.controls.maxAzimuthAngle = 1.2
    this.controls.addEventListener('start', this.onInteraction)

    const canvas = this.renderer.domElement
    canvas.addEventListener('pointerdown', this.onPointerDown)
    canvas.addEventListener('pointerup', this.onPointerUp)

    this.resizeObserver = new ResizeObserver(() => this.resize())
    this.resizeObserver.observe(container)
    this.resize()

    this.renderer.setAnimationLoop(() => this.render())
  }

  /** Takes the latest values to draw. The pumps are rebuilt only when the list of devices changes. */
  update(pumps: PlantPump[]): void {
    const same =
      pumps.length === this.units.length && pumps.every((pump, index) => pump.deviceId === this.units[index]!.deviceId)
    if (!same) {
      this.rebuild(pumps)
    }

    pumps.forEach((pump, index) => {
      this.units[index]!.visual = pump.visual
    })
  }

  /** Moves the camera to one pump, or back to the whole row for null. */
  select(deviceId: string | null): void {
    if (deviceId !== this.selected) {
      this.selected = deviceId
      this.focusing = true
    }
  }

  dispose(): void {
    this.renderer.setAnimationLoop(null)
    this.resizeObserver.disconnect()
    this.controls.removeEventListener('start', this.onInteraction)
    this.controls.dispose()

    const canvas = this.renderer.domElement
    canvas.removeEventListener('pointerdown', this.onPointerDown)
    canvas.removeEventListener('pointerup', this.onPointerUp)

    disposeTree(this.scene)
    this.particleGeometry.dispose()
    Object.values(this.materials).forEach((material) => material.dispose())
    this.scene.environment?.dispose()
    this.renderer.dispose()
    canvas.remove()
  }

  private addLights(): void {
    this.scene.add(new THREE.HemisphereLight(0xbfd4ff, 0x1a1d22, 0.5))

    const key = new THREE.DirectionalLight(0xffffff, 2.2)
    key.position.set(-7, 14, 10)
    key.castShadow = true
    key.shadow.mapSize.set(2048, 2048)
    key.shadow.camera.left = -16
    key.shadow.camera.right = 16
    key.shadow.camera.top = 12
    key.shadow.camera.bottom = -8
    key.shadow.camera.far = 50
    key.shadow.bias = -0.0005
    this.scene.add(key)
  }

  private addFloor(): void {
    const floor = new THREE.Mesh(new THREE.PlaneGeometry(120, 120), this.materials.floor)
    floor.rotation.x = -Math.PI / 2
    floor.receiveShadow = true
    this.scene.add(floor)

    const grid = new THREE.GridHelper(120, 120, 0x2c343f, 0x1f252d)
    grid.position.y = 0.003
    this.scene.add(grid)
  }

  private rebuild(pumps: PlantPump[]): void {
    disposeTree(this.plant)
    this.plant.clear()
    this.units = []
    this.hitBoxes = []
    if (pumps.length === 0) {
      return
    }

    const xs = pumps.map((_, index) => (index - (pumps.length - 1) / 2) * SPACING)
    const first = xs[0]!
    const last = xs[xs.length - 1]!
    const inlet = first - 3.5
    const outlet = last + 3.5

    // The two headers every pump shares: water arrives low at the front and leaves high at the back.
    this.plant.add(
      this.pipe(
        new THREE.Vector3(inlet, SUCTION_HEADER.y, SUCTION_HEADER.z),
        new THREE.Vector3(last + 1.2, SUCTION_HEADER.y, SUCTION_HEADER.z),
        HEADER_RADIUS,
      ),
      this.pipe(
        new THREE.Vector3(first - 1.2, DISCHARGE_HEADER_Y, CASING_Z),
        new THREE.Vector3(outlet, DISCHARGE_HEADER_Y, CASING_Z),
        HEADER_RADIUS,
      ),
    )

    // Posts under the high header, between the pumps so they hide nothing.
    for (const x of [first - SPACING / 2, ...xs.map((value) => value + SPACING / 2)]) {
      const post = new THREE.Mesh(new THREE.BoxGeometry(0.12, DISCHARGE_HEADER_Y - HEADER_RADIUS, 0.12), this.materials.darkSteel)
      post.position.set(x, (DISCHARGE_HEADER_Y - HEADER_RADIUS) / 2, CASING_Z)
      post.castShadow = true
      this.plant.add(post)
    }

    pumps.forEach((pump, index) => {
      const unit = this.buildUnit(pump, xs[index]!, inlet, outlet)
      this.units.push(unit)
      this.plant.add(unit.group, ...unit.streams.map((stream) => stream.particles))
    })

    // Wide enough to see the whole row and both ends of the headers.
    this.rowHalfWidth = (last - first) / 2 + 4.5
    this.resize()
  }

  private buildUnit(pump: PlantPump, x: number, inlet: number, outlet: number): PumpUnit {
    const m = this.materials
    const group = new THREE.Group()
    group.position.x = x

    const add = (geometry: THREE.BufferGeometry, material: THREE.Material, px: number, py: number, pz: number) => {
      const mesh = new THREE.Mesh(geometry, material)
      mesh.position.set(px, py, pz)
      mesh.castShadow = true
      mesh.receiveShadow = true
      group.add(mesh)
      return mesh
    }

    // Concrete plinth, then the machine from back to front: motor, coupling, bearing housing, casing.
    add(new THREE.BoxGeometry(1.9, PLINTH_HEIGHT, 4.2), m.concrete, 0, PLINTH_HEIGHT / 2, -0.8)

    const motorZ = -1.75
    add(alongZ(new THREE.CylinderGeometry(0.46, 0.46, 1.35, 40)), m.paint, 0, SHAFT_HEIGHT, motorZ)
    for (let fin = 0; fin < 9; fin++) {
      add(alongZ(new THREE.CylinderGeometry(0.5, 0.5, 0.035, 40)), m.paint, 0, SHAFT_HEIGHT, motorZ - 0.52 + fin * 0.13)
    }
    add(alongZ(new THREE.CylinderGeometry(0.44, 0.48, 0.28, 40)), m.darkSteel, 0, SHAFT_HEIGHT, motorZ - 0.8)
    add(new THREE.BoxGeometry(0.34, 0.2, 0.42), m.darkSteel, 0, SHAFT_HEIGHT + 0.52, motorZ)
    add(new THREE.BoxGeometry(0.9, SHAFT_HEIGHT - 0.44 - PLINTH_HEIGHT, 1.1), m.darkSteel, 0, (SHAFT_HEIGHT - 0.44 + PLINTH_HEIGHT) / 2, motorZ)

    add(alongZ(new THREE.CylinderGeometry(0.07, 0.07, 1.6, 16)), m.steel, 0, SHAFT_HEIGHT, -0.3)
    add(alongZ(new THREE.CylinderGeometry(0.2, 0.2, 0.4, 24)), m.guard, 0, SHAFT_HEIGHT, -0.82)

    // Its own material, because each pump's bearing glows by its own temperature.
    const bearing = m.bearing.clone()
    add(alongZ(new THREE.CylinderGeometry(0.3, 0.3, 0.95, 32)), bearing, 0, SHAFT_HEIGHT, -0.08)
    add(new THREE.BoxGeometry(0.5, SHAFT_HEIGHT - 0.28 - PLINTH_HEIGHT, 0.6), m.darkSteel, 0, (SHAFT_HEIGHT - 0.28 + PLINTH_HEIGHT) / 2, -0.08)
    const bearingLight = new THREE.PointLight(HOT, 0, 3.5, 2)
    bearingLight.position.set(0, SHAFT_HEIGHT + 0.55, -0.08)
    group.add(bearingLight)

    // The casing is a drum with a glass front, so the impeller can be seen turning inside it.
    const wall = add(alongZ(new THREE.CylinderGeometry(CASING_RADIUS, CASING_RADIUS, 0.44, 56, 1, true)), m.paintBothSides, 0, SHAFT_HEIGHT, CASING_Z)
    wall.receiveShadow = false
    add(new THREE.CircleGeometry(CASING_RADIUS, 56), m.paint, 0, SHAFT_HEIGHT, CASING_Z - 0.22)
    add(new THREE.TorusGeometry(CASING_RADIUS, 0.05, 12, 56), m.steel, 0, SHAFT_HEIGHT, CASING_Z + 0.22)
    const glass = add(new THREE.CircleGeometry(CASING_RADIUS, 56), m.glass, 0, SHAFT_HEIGHT, CASING_Z + 0.22)
    glass.castShadow = false
    for (const side of [-1, 1]) {
      add(new THREE.BoxGeometry(0.18, 0.3, 0.5), m.darkSteel, side * 0.5, PLINTH_HEIGHT + 0.15, CASING_Z)
    }

    const impeller = new THREE.Group()
    impeller.position.set(0, SHAFT_HEIGHT, CASING_Z)
    group.add(impeller)
    impeller.add(new THREE.Mesh(alongZ(new THREE.CylinderGeometry(0.13, 0.13, 0.3, 24)), m.bronze))
    const shroud = new THREE.Mesh(new THREE.CircleGeometry(0.6, 48), m.bronze)
    shroud.position.z = -0.12
    impeller.add(shroud)
    for (let blade = 0; blade < 6; blade++) {
      const angle = (blade / 6) * Math.PI * 2
      const vane = new THREE.Mesh(new THREE.BoxGeometry(0.5, 0.045, 0.2), m.bronze)
      vane.position.set(Math.cos(angle) * 0.34, Math.sin(angle) * 0.34, 0)
      // Swept back from the direction of rotation, the way a centrifugal impeller's vanes are.
      vane.rotation.z = angle + 0.95
      impeller.add(vane)
    }

    // Suction comes up into the casing from the low header in front. Discharge leaves from the top.
    const casingBottom = SHAFT_HEIGHT - CASING_RADIUS
    const casingTop = SHAFT_HEIGHT + CASING_RADIUS
    const suctionCorner = new THREE.Vector3(0, SUCTION_HEADER.y, CASING_Z)
    group.add(
      this.pipe(new THREE.Vector3(0, SUCTION_HEADER.y, SUCTION_HEADER.z), suctionCorner, PIPE_RADIUS),
      this.pipe(suctionCorner, new THREE.Vector3(0, casingBottom + 0.05, CASING_Z), PIPE_RADIUS),
      this.pipe(new THREE.Vector3(0, casingTop - 0.05, CASING_Z), new THREE.Vector3(0, DISCHARGE_HEADER_Y, CASING_Z), PIPE_RADIUS),
    )
    add(new THREE.CylinderGeometry(0.25, 0.25, 0.06, 24), m.steel, 0, casingTop + 0.12, CASING_Z)
    add(new THREE.CylinderGeometry(0.25, 0.25, 0.06, 24), m.steel, 0, casingBottom - 0.12, CASING_Z)

    // The discharge pressure gauge, on the riser, facing the camera.
    const gaugeY = 2.75
    const gaugeZ = CASING_Z + PIPE_RADIUS + 0.1
    add(alongZ(new THREE.CylinderGeometry(0.24, 0.24, 0.08, 32)), m.darkSteel, 0, gaugeY, gaugeZ)
    add(new THREE.CircleGeometry(0.21, 32), m.gaugeFace, 0, gaugeY, gaugeZ + 0.045).castShadow = false
    const needle = add(new THREE.BoxGeometry(0.025, 0.18, 0.01).translate(0, 0.07, 0), m.needle, 0, gaugeY, gaugeZ + 0.055)
    needle.castShadow = false

    // The beacon stands at the front corner of the plinth, where nothing hides it.
    const lamp = m.lamp.clone()
    const beaconX = 1.15
    const beaconZ = 1.05
    const lampY = 2.55
    add(new THREE.CylinderGeometry(0.035, 0.035, lampY, 12), m.darkSteel, beaconX, lampY / 2, beaconZ)
    add(new THREE.CylinderGeometry(0.11, 0.11, 0.2, 20), lamp, beaconX, lampY + 0.1, beaconZ).castShadow = false
    add(new THREE.CylinderGeometry(0.12, 0.12, 0.03, 20), m.darkSteel, beaconX, lampY + 0.215, beaconZ)
    const lampLight = new THREE.PointLight(0xffffff, 0, 7, 2)
    lampLight.position.set(beaconX, lampY + 0.1, beaconZ)
    group.add(lampLight)

    const label = createLabel(pump.deviceId, pump.name)
    label.position.set(0, DISCHARGE_HEADER_Y + 0.75, CASING_Z)
    group.add(label)

    const ring = new THREE.Mesh(new THREE.RingGeometry(2.25, 2.33, 72), m.selection)
    ring.rotation.x = -Math.PI / 2
    ring.position.set(0, 0.012, -0.5)
    ring.scale.y = 1.25
    ring.visible = false
    group.add(ring)

    // Something generous to click on. It draws nothing.
    const hit = new THREE.Mesh(new THREE.BoxGeometry(2.6, 3.4, 4.8), m.invisible)
    hit.position.set(0, 1.7, -0.5)
    hit.userData.deviceId = pump.deviceId
    group.add(hit)
    this.hitBoxes.push(hit)

    const suction = this.stream([
      new THREE.Vector3(inlet, SUCTION_HEADER.y, SUCTION_HEADER.z),
      new THREE.Vector3(x, SUCTION_HEADER.y, SUCTION_HEADER.z),
      new THREE.Vector3(x, SUCTION_HEADER.y, CASING_Z),
      new THREE.Vector3(x, casingBottom, CASING_Z),
    ])
    const discharge = this.stream([
      new THREE.Vector3(x, casingTop, CASING_Z),
      new THREE.Vector3(x, DISCHARGE_HEADER_Y, CASING_Z),
      new THREE.Vector3(outlet, DISCHARGE_HEADER_Y, CASING_Z),
    ])

    return {
      deviceId: pump.deviceId,
      x,
      group,
      impeller,
      bearing,
      bearingLight,
      needle,
      lamp,
      lampLight,
      ring,
      streams: [suction, discharge],
      visual: idleVisual,
      speed: 0,
      flow: 0,
      glow: 0,
      gaugeAngle: idleVisual.gaugeAngle,
    }
  }

  /** A clear pipe from one point to another, with a ball at each end so that corners join up. */
  private pipe(from: THREE.Vector3, to: THREE.Vector3, radius: number): THREE.Group {
    const group = new THREE.Group()
    const direction = to.clone().sub(from)
    const tube = new THREE.Mesh(new THREE.CylinderGeometry(radius, radius, direction.length(), 24, 1, true), this.materials.pipe)
    tube.position.copy(from).addScaledVector(direction, 0.5)
    tube.quaternion.setFromUnitVectors(new THREE.Vector3(0, 1, 0), direction.clone().normalize())
    group.add(tube)

    for (const end of [from, to]) {
      const joint = new THREE.Mesh(new THREE.SphereGeometry(radius, 16, 12), this.materials.pipe)
      joint.position.copy(end)
      group.add(joint)
    }

    return group
  }

  private stream(points: THREE.Vector3[]): Stream {
    const path = new THREE.CurvePath<THREE.Vector3>()
    for (let index = 1; index < points.length; index++) {
      path.add(new THREE.LineCurve3(points[index - 1]!, points[index]!))
    }

    const length = path.getLength()
    const particles = new THREE.InstancedMesh(this.particleGeometry, this.materials.water, Math.round(length * PARTICLES_PER_METER))
    particles.frustumCulled = false
    return { path, length, particles, phase: Math.random() }
  }

  private resize(): void {
    const width = this.container.clientWidth
    const height = this.container.clientHeight
    if (width === 0 || height === 0) {
      return
    }

    this.renderer.setSize(width, height)
    this.camera.aspect = width / height
    this.camera.updateProjectionMatrix()

    // Far enough back for the whole row to fit across the view, however wide or narrow the page is.
    const halfVertical = THREE.MathUtils.degToRad(this.camera.fov / 2)
    const halfHorizontal = Math.atan(Math.tan(halfVertical) * this.camera.aspect)
    // The suction header runs in front of the point the camera looks at, so it needs the extra room.
    this.overviewDistance = THREE.MathUtils.clamp((1.25 * this.rowHalfWidth) / Math.tan(halfHorizontal), 11, 34)
    this.focusing = true
  }

  private render(): void {
    // A tab that was in the background comes back with one very long frame. Treat it as a short one.
    const seconds = Math.min(this.clock.getDelta(), 0.1)
    const now = this.clock.elapsedTime

    for (const unit of this.units) {
      this.animate(unit, seconds, now)
    }

    this.moveCamera(seconds, now)
    this.controls.update()
    this.renderer.render(this.scene, this.camera)
  }

  private animate(unit: PumpUnit, seconds: number, now: number): void {
    const { visual } = unit
    const still = this.options.reducedMotion

    // A rotor has inertia: it comes up to speed quickly under power and coasts down slowly without it.
    unit.speed = approach(unit.speed, visual.running ? RUNNING_SPEED : 0, seconds, visual.running ? 0.6 : 1.8)
    unit.impeller.rotation.z -= unit.speed * seconds

    unit.flow = approach(unit.flow, visual.flow, seconds, 0.5)
    for (const stream of unit.streams) {
      stream.phase = (stream.phase + (seconds * PARTICLE_SPEED * unit.flow) / stream.length) % 1
      const count = stream.particles.count
      for (let index = 0; index < count; index++) {
        stream.path.getPointAt((stream.phase + index / count) % 1, this.dummy.position)
        this.dummy.updateMatrix()
        stream.particles.setMatrixAt(index, this.dummy.matrix)
      }
      stream.particles.instanceMatrix.needsUpdate = true
    }

    unit.glow = approach(unit.glow, visual.glow, seconds, 0.4)
    unit.bearing.emissive.lerpColors(COOL, HOT, unit.glow)
    unit.bearing.emissiveIntensity = 0.4 + 2.4 * unit.glow
    unit.bearingLight.intensity = 6 * unit.glow

    unit.gaugeAngle = approach(unit.gaugeAngle, visual.gaugeAngle, seconds, 0.25)
    unit.needle.rotation.z = -unit.gaugeAngle

    // Vibration is far too fast and too small to see, so it is drawn as a jitter that grows with it.
    const jitter = still ? 0 : visual.shake
    unit.group.position.set(unit.x + (Math.random() - 0.5) * 0.05 * jitter, (Math.random() - 0.5) * 0.02 * jitter, 0)
    unit.group.rotation.z = (Math.random() - 0.5) * 0.012 * jitter

    const { color, flashing } = visual.beacon
    if (color === 'off') {
      unit.lamp.emissive.setHex(0x000000)
      unit.lampLight.intensity = 0
    } else {
      const lit = !flashing || still || Math.floor(now * 3) % 2 === 0
      unit.lamp.emissive.setHex(BEACON_COLORS[color])
      unit.lamp.emissiveIntensity = lit ? 3 : 0.2
      unit.lampLight.color.setHex(BEACON_COLORS[color])
      unit.lampLight.intensity = lit ? 14 : 0
    }

    unit.ring.visible = unit.deviceId === this.selected
  }

  private moveCamera(seconds: number, now: number): void {
    const focus = this.units.find((unit) => unit.deviceId === this.selected)

    // After a selection, or a resize, the camera is flown to its place. Once the visitor takes hold of
    // it, it is theirs.
    if (this.focusing) {
      const target = focus === undefined ? OVERVIEW_TARGET : new THREE.Vector3(focus.x, 1.5, -0.2)
      const wanted =
        focus === undefined
          ? OVERVIEW_DIRECTION.clone().multiplyScalar(this.overviewDistance)
          : FOCUS_DIRECTION.clone().multiplyScalar(FOCUS_DISTANCE)
      const ease = 1 - Math.exp(-seconds / 0.35)

      this.controls.target.lerp(target, ease)
      const offset = this.camera.position.clone().sub(this.controls.target).lerp(wanted, ease)
      this.camera.position.copy(this.controls.target).add(offset)

      if (this.controls.target.distanceTo(target) < 0.01 && offset.distanceTo(wanted) < 0.01) {
        this.focusing = false
      }
    }

    // Left alone, the overview drifts slowly from side to side, so the scene reads as three dimensional.
    const idle = now - this.lastInteraction > 6
    this.controls.autoRotate = idle && focus === undefined && !this.options.reducedMotion
    if (this.controls.autoRotate) {
      const azimuth = this.controls.getAzimuthalAngle()
      if (Math.abs(azimuth) > 0.38) {
        this.swayDirection = Math.sign(azimuth)
      }
      this.controls.autoRotateSpeed = 0.5 * this.swayDirection
    }
  }

  private readonly onInteraction = (): void => {
    this.lastInteraction = this.clock.elapsedTime
    this.focusing = false
  }

  private readonly onPointerDown = (event: PointerEvent): void => {
    this.pointerDown = { x: event.clientX, y: event.clientY }
  }

  // A press and release in one place is a click. Anything else was a drag to turn the camera.
  private readonly onPointerUp = (event: PointerEvent): void => {
    const down = this.pointerDown
    this.pointerDown = null
    if (down === null || Math.hypot(event.clientX - down.x, event.clientY - down.y) > 5) {
      return
    }

    const bounds = this.renderer.domElement.getBoundingClientRect()
    const pointer = new THREE.Vector2(
      ((event.clientX - bounds.left) / bounds.width) * 2 - 1,
      -((event.clientY - bounds.top) / bounds.height) * 2 + 1,
    )
    this.raycaster.setFromCamera(pointer, this.camera)
    const hit = this.raycaster.intersectObjects(this.hitBoxes, false)[0]
    this.options.onSelect((hit?.object.userData.deviceId as string | undefined) ?? null)
  }
}

function createMaterials() {
  return {
    floor: new THREE.MeshStandardMaterial({ color: 0x161a20, roughness: 0.95, metalness: 0 }),
    concrete: new THREE.MeshStandardMaterial({ color: 0x5d6166, roughness: 0.9, metalness: 0 }),
    paint: new THREE.MeshStandardMaterial({ color: 0x2a6a9e, roughness: 0.45, metalness: 0.35 }),
    paintBothSides: new THREE.MeshStandardMaterial({ color: 0x2a6a9e, roughness: 0.45, metalness: 0.35, side: THREE.DoubleSide }),
    steel: new THREE.MeshStandardMaterial({ color: 0xa9b1ba, roughness: 0.3, metalness: 0.9 }),
    darkSteel: new THREE.MeshStandardMaterial({ color: 0x2b3036, roughness: 0.55, metalness: 0.6 }),
    guard: new THREE.MeshStandardMaterial({ color: 0xf2b705, roughness: 0.6, metalness: 0.1 }),
    bronze: new THREE.MeshStandardMaterial({ color: 0xc8964e, roughness: 0.3, metalness: 0.9, side: THREE.DoubleSide }),
    bearing: new THREE.MeshStandardMaterial({ color: 0x40464d, roughness: 0.45, metalness: 0.6, emissive: 0x000000 }),
    glass: new THREE.MeshStandardMaterial({ color: 0xcfeaf5, roughness: 0.05, metalness: 0, transparent: true, opacity: 0.14, depthWrite: false }),
    pipe: new THREE.MeshStandardMaterial({ color: 0x9fd0e6, roughness: 0.1, metalness: 0, transparent: true, opacity: 0.2, depthWrite: false, side: THREE.DoubleSide }),
    water: new THREE.MeshStandardMaterial({ color: 0x0b2a38, emissive: 0x5fd4ff, emissiveIntensity: 1.6, roughness: 0.4 }),
    gaugeFace: new THREE.MeshStandardMaterial({ color: 0xf4f4f0, roughness: 0.6, emissive: 0xffffff, emissiveIntensity: 0.25 }),
    needle: new THREE.MeshBasicMaterial({ color: 0xd0271d }),
    lamp: new THREE.MeshStandardMaterial({ color: 0x3a3d41, roughness: 0.3, emissive: 0x000000 }),
    selection: new THREE.MeshBasicMaterial({ color: 0x4da3ff, side: THREE.DoubleSide }),
    invisible: new THREE.MeshBasicMaterial({ transparent: true, opacity: 0, depthWrite: false }),
  }
}

/** A plate that always faces the camera, with the pump's tag on it and its name underneath. */
function createLabel(tag: string, name: string): THREE.Sprite {
  const canvas = document.createElement('canvas')
  canvas.width = 512
  canvas.height = 160
  const context = canvas.getContext('2d')!

  context.fillStyle = 'rgba(14, 17, 22, 0.78)'
  context.beginPath()
  context.roundRect(4, 4, 504, 152, 22)
  context.fill()
  context.strokeStyle = 'rgba(255, 255, 255, 0.22)'
  context.lineWidth = 3
  context.stroke()

  context.textAlign = 'center'
  context.fillStyle = '#ffffff'
  context.font = '700 68px system-ui, -apple-system, "Segoe UI", sans-serif'
  context.fillText(tag, 256, name === '' ? 104 : 78)
  context.fillStyle = '#a9b4c0'
  context.font = '400 36px system-ui, -apple-system, "Segoe UI", sans-serif'
  context.fillText(name, 256, 128)

  const texture = new THREE.CanvasTexture(canvas)
  texture.colorSpace = THREE.SRGBColorSpace
  const sprite = new THREE.Sprite(new THREE.SpriteMaterial({ map: texture, depthWrite: false }))
  sprite.scale.set(2.4, 0.75, 1)
  return sprite
}

/** Frees the GPU memory held by everything under an object. Shared materials are freed by their owner. */
function disposeTree(root: THREE.Object3D): void {
  root.traverse((object) => {
    if (object instanceof THREE.Mesh || object instanceof THREE.Sprite || object instanceof THREE.LineSegments) {
      if (object.geometry !== undefined) {
        ;(object.geometry as THREE.BufferGeometry).dispose()
      }

      const material = object.material as THREE.Material | THREE.Material[]
      for (const each of Array.isArray(material) ? material : [material]) {
        if ('map' in each && each.map instanceof THREE.Texture) {
          each.map.dispose()
        }
        each.dispose()
      }
    }
  })
}
