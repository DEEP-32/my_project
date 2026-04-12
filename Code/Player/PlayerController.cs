namespace MyGame.Player;

public sealed class PlayerController : Component
{
	[Property, Group( "Settings" )] public float MaxSpeed { get; set; } = 200f;
	[Property, Group( "Settings" )] public float GroundAcceleration { get; set; } = 12f;
	[Property, Group( "Settings" )] public float JumpStrength { get; set; } = 400f;
	[Property, Group("Friction")] public float GroundFriction { get; set; } = 1f;
	[Property, Group( "Friction" )] public float CrouchFriction { get; set; } = .5f;
	[Property, Group( "Settings" )] public float AirControlMultiplier { get; set; } = 0.3f; // 30% of ground control


	[Property, Group( "Curves" )] public Curve AccelerationCurve { get; set; }
	[Property, Group( "Curves" )] public Curve FrictionCurve { get; set; }

	// ── Crouch ────────────────────────────────────────────────────────────
	[Property, Group( "Crouch" )] public float CrouchedHeight { get; set; } = 36f;
	[Property, Group( "Crouch" )] public float CrouchSlideForce { get; set; } = 600f;
	[Property, Group( "Crouch" )] public float CrouchHeadCheckRadius { get; set; } = 14f;

	[Property] public CharacterController Controller { get; set; }

	// ── Camera ────────────────────────────────────────────────────────────
	[Property, Feature( "Camera" )] public bool ThirdPerson { get; set; } = true;
	[Property, Feature( "Camera" )] public bool HideBodyInFirstPerson { get; set; } = true;
	[Property, Feature( "Camera" )] public float EyeDistanceFromTop { get; set; } = 8f;
	[Property, Feature( "Camera" )] public Vector3 CameraOffset { get; set; } = new Vector3( 256f, 0f, 12f );
	[Property, Feature( "Camera" )] public float PitchClamp { get; set; } = 90f;
	[Property, Feature( "Camera" )] public float LookSensitivity { get; set; } = 1f;
	[Property, Feature( "Camera" )][InputAction] public string ToggleCameraModeButton { get; set; } = "view";
	[Property, Feature( "Camera" )] public ModelRenderer Renderer { get; set; }

	[Property,Feature("Gravity")] public float GravityScale { get; set; } = 1f;
	[Property, Feature( "Gravity" )] public float FallingGravityScale { get; set; } = 1.5f;

	[Property, Feature( "Gravity" )] public float TerminalVelocity { get; set; } = 600f;

	[Property,Feature("Debug")] public bool DebugLog { get; set; } = true;

	// ── Runtime state ──────────────────────────────────────────────────────
	[Sync( SyncFlags.Interpolate )] public Angles EyeAngles { get; set; }
	public Transform EyeTransform { get; private set; }
	public Vector3 EyePosition => EyeTransform.Position;
	public bool IsCrouching { get; private set; }

	private float _standingHeight;
	private float _cameraDistance = 100f;
	private float _eyeZ;
	private float _accelTime = 0f;
	private CameraComponent _camera;

	// ── Lifecycle ──────────────────────────────────────────────────────────
	protected override void OnAwake()
	{
		_camera = Scene.GetAll<CameraComponent>().FirstOrDefault();
		_standingHeight = Controller?.Height ?? 72f;
	}

	protected override void OnEnabled()
	{
		base.OnEnabled();
		if ( !Scene.IsEditor )
		{
			var initial = WorldRotation.Angles();
			initial.pitch = 0f;
			initial.roll = 0f;
			EyeAngles = initial;
		}
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( IsProxy ) return;

		UpdateEyeAngles();
		UpdateEyeTransform();
		UpdateCameraPosition();
		UpdateBodyVisibility();
	}

	protected override void OnFixedUpdate()
	{
		if ( Controller == null || IsProxy ) return;

		WorldRotation = Rotation.Identity;

		var input = Input.AnalogMove;
		var yawRot = Rotation.FromYaw( EyeAngles.yaw );
		var wishDir = (yawRot * new Vector3( input.x, input.y, 0f )).Normal;
		bool hasInput = !wishDir.IsNearlyZero();

		ApplyFriction( hasInput );
		ApplyAcceleration( wishDir, hasInput );
		ApplyJump();
		ApplyCrouch( wishDir );
		ApplyGravity();

		Log.Info( $"PlayerController : after applying everything , before calling move in FixedUpdate : Velocity : {Controller.Velocity}" );

		Controller.Move();
	}

	// ── Movement ───────────────────────────────────────────────────────────

	private void ApplyFriction( bool hasInput )
	{
		if ( Controller.IsOnGround && Controller.Velocity.Length > 0.1f )
		{
			float speedPct = Controller.Velocity.Length / MaxSpeed;
			float friction = hasInput
				? (IsCrouching ? CrouchFriction : GroundFriction)
				: FrictionCurve.Evaluate( speedPct ) * 2.0f;

			Controller.ApplyFriction( friction );
		}
		else if ( Controller.Velocity.Length <= 0.1f )
		{
			Controller.Velocity = Vector3.Zero;
		}
	}

	private void ApplyAcceleration( Vector3 wishDir, bool hasInput )
	{
		// Crouching on ground — no direction change, locked into slide
		if ( IsCrouching && Controller.IsOnGround ) return;

		if ( !hasInput ) { _accelTime = 0f; return; }

		bool isAirborne = !Controller.IsOnGround;

		_accelTime = MathX.Clamp( _accelTime + Time.Delta, 0f, 1f );
		float curve = AccelerationCurve.Evaluate( _accelTime );
		float accelFrame = GroundAcceleration * curve;

		// Reduce acceleration in air
		if ( isAirborne )
			accelFrame *= AirControlMultiplier;

		// Reduce max speed in air
		float maxSpeed = MaxSpeed;

		float currentInWish = Vector3.Dot( Controller.Velocity, wishDir );
		float addSpeed = accelFrame * Time.Delta * (maxSpeed - currentInWish) * AirControlMultiplier;

		if ( addSpeed > 0f )
		{
			Controller.Velocity += wishDir * addSpeed;
		}

		if ( Controller.IsOnGround && IsCrouching)
		{
			var hz = Controller.Velocity.WithZ( 0f ).ClampLength( maxSpeed );
			Controller.Velocity = hz.WithZ( Controller.Velocity.z );
		}
	}

	private void ApplyGravity()
	{
		if ( !Controller.IsOnGround )
		{
			float scale = Controller.Velocity.z < 0f ? FallingGravityScale : GravityScale;
			Controller.Velocity += Scene.PhysicsWorld.Gravity * scale * Time.Delta;

			if ( Controller.Velocity.z < -TerminalVelocity )
				Controller.Velocity = Controller.Velocity.WithZ( -TerminalVelocity );
		}
		else
		{
			Controller.Velocity = Controller.Velocity.WithZ( 0f );
		}
	}

	private void ApplyJump()
	{
		if ( Controller.IsOnGround && Input.Pressed( "Jump" ) )
		{
			if ( IsCrouching && CanUncrouch() )
				SetCrouch( false );

			Controller.Punch( Vector3.Up * JumpStrength );
		}
	}

	// ── Crouch ─────────────────────────────────────────────────────────────

	private void ApplyCrouch( Vector3 wishDir )
	{
		bool wantsCrouch = Input.Down( "duck" );

		if ( wantsCrouch && !IsCrouching )
		{
			SetCrouch( true );

			// One-shot impulse, no Time.Delta scaling — fires instantly
			if ( Controller.IsOnGround && Controller.Velocity.WithZ( 0f ).Length > MaxSpeed * 0.5f )
			{
				var slideDir = Controller.Velocity.WithZ( 0f ).Normal;
				Controller.Punch( slideDir * CrouchSlideForce );
			}
		}
		else if ( !wantsCrouch && IsCrouching )
		{
			if ( CanUncrouch() )
				SetCrouch( false );
		}
	}

	private void SetCrouch( bool crouch )
	{
		if ( IsCrouching == crouch ) return;

		IsCrouching = crouch;

		if ( Controller == null ) return;

		float diff = _standingHeight - CrouchedHeight;

		if ( crouch )
		{
			Controller.Height = CrouchedHeight;
			// Move player down so feet stay planted
			//WorldPosition -= Vector3.Up * diff * 0.5f;
			if(Renderer != null )
			{
				Renderer.GameObject.LocalScale = Renderer.GameObject.LocalScale.WithZ( .5f * _standingHeight );
			}
		}
		else
		{
			Controller.Height = _standingHeight;
			// Move player up to standing position
			//WorldPosition += Vector3.Up * diff * 0.5f;
			if ( Renderer != null )
			{
				Renderer.GameObject.LocalScale = Renderer.GameObject.LocalScale.WithZ( _standingHeight );
			}
		}
	}

	private bool CanUncrouch()
	{
		// Trace upward to check for ceiling
		var headPos = WorldPosition + Vector3.Up * CrouchedHeight;
		var tr = Scene.Trace
			.Sphere( CrouchHeadCheckRadius, headPos, headPos + Vector3.Up * (_standingHeight - CrouchedHeight) )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		return !tr.Hit;
	}

	// ── Camera ─────────────────────────────────────────────────────────────

	private void UpdateEyeAngles()
	{
		var delta = Input.AnalogLook * LookSensitivity;
		var angles = EyeAngles + delta;
		angles.roll = 0f;
		if ( PitchClamp > 0f )
			angles.pitch = angles.pitch.Clamp( -PitchClamp, PitchClamp );
		EyeAngles = angles;
	}

	private void UpdateEyeTransform()
	{
		// Eye height adjusts with crouch
		float currentHeight = IsCrouching ? CrouchedHeight : _standingHeight;
		float eyeHeight = currentHeight - EyeDistanceFromTop;
		var worldEyePos = WorldPosition + Vector3.Up * eyeHeight;
		EyeTransform = new Transform( worldEyePos, EyeAngles.ToRotation() );
	}

	private void UpdateCameraPosition()
	{
		if ( _camera == null ) return;

		if ( !string.IsNullOrWhiteSpace( ToggleCameraModeButton ) &&
			Input.Pressed( ToggleCameraModeButton ) )
		{
			ThirdPerson = !ThirdPerson;
			_cameraDistance = 20f;
		}

		Rotation rot = EyeTransform.Rotation;
		Vector3 from = EyeTransform.Position;

		if ( Controller != null && Controller.IsOnGround && _eyeZ != 0f )
			from.z = _eyeZ.LerpTo( from.z, Time.Delta * 50f );

		_eyeZ = from.z;

		if ( ThirdPerson )
		{
			var offset = rot.Forward * -CameraOffset.x
					   + rot.Up * CameraOffset.z
					   + rot.Right * CameraOffset.y;

			var tr = Scene.Trace
				.FromTo( from, from + offset )
				.IgnoreGameObjectHierarchy( GameObject.Root )
				.Radius( 8f )
				.Run();

			if ( tr.StartedSolid )
				_cameraDistance = _cameraDistance.LerpTo( offset.Length, Time.Delta * 100f );
			else if ( tr.Distance < _cameraDistance )
				_cameraDistance = _cameraDistance.LerpTo( tr.Distance, Time.Delta * 200f );
			else
				_cameraDistance = _cameraDistance.LerpTo( tr.Distance, Time.Delta * 2f );

			from += offset.Normal * _cameraDistance;
		}

		_camera.WorldPosition = from;
		_camera.WorldRotation = rot;
		_camera.FieldOfView = Preferences.FieldOfView;
	}

	private void UpdateBodyVisibility()
	{
		if ( Renderer == null ) return;

		bool hide = !ThirdPerson && HideBodyInFirstPerson && !IsProxy
				 || (!IsProxy && _cameraDistance < 20f);

		Renderer.GameObject.Tags.Set( "viewer", hide );

		if ( _camera != null && !_camera.RenderExcludeTags.Contains( "viewer" ) )
			_camera.RenderExcludeTags.Add( "viewer" );
	}
}
