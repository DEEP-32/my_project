namespace MyGame.Player;

public sealed class PlayerController : Component
{
	[Property, Group( "Settings" )] public float MaxSpeed { get; set; } = 200f;
	[Property, Group( "Settings" )] public float GroundAcceleration { get; set; } = 12f;
	[Property, Group( "Settings" )] public float JumpStrength { get; set; } = 400f;
	[Property, Group( "Settings" )] public float RiseGravityScale { get; set; } = 1f;   // lighter going up
	[Property, Group( "Settings" )] public float FallGravityScale { get; set; } = 2.5f; // heavier coming down

	[Property, Group( "Curves" )] public Curve AccelerationCurve { get; set; }
	[Property, Group( "Curves" )] public Curve FrictionCurve { get; set; }

	[Property] public CharacterController Controller { get; set; }

	// ── Camera settings (mirrored from the original) ──────────────────────
	[Property, Feature( "Camera" )] public bool ThirdPerson { get; set; } = true;
	[Property, Feature( "Camera" )] public bool HideBodyInFirstPerson { get; set; } = true;
	[Property, Feature( "Camera" )] public float EyeDistanceFromTop { get; set; } = 8f;
	[Property, Feature( "Camera" )] public Vector3 CameraOffset { get; set; } = new Vector3( 256f, 0f, 12f );
	[Property, Feature( "Camera" )] public float PitchClamp { get; set; } = 90f;
	[Property, Feature( "Camera" )] public float LookSensitivity { get; set; } = 1f;
	[Property, Feature( "Camera" )][InputAction] public string ToggleCameraModeButton { get; set; } = "view";

	// Optional: the skinned body object so we can hide it in first person
	[Property, Feature( "Camera" )] public ModelRenderer Renderer { get; set; }

	// ── Runtime state ──────────────────────────────────────────────────────
	[Sync( SyncFlags.Interpolate )]
	public Angles EyeAngles { get; set; }

	public Transform EyeTransform { get; private set; }

	public Vector3 EyePosition => EyeTransform.Position;

	private float _cameraDistance = 100f;
	private float _eyeZ;

	private float _accelTime = 0f;
	private CameraComponent _camera;

	// ── Lifecycle ──────────────────────────────────────────────────────────
	protected override void OnAwake()
	{
		_camera = Scene.GetAll<CameraComponent>().FirstOrDefault();
	}

	protected override void OnEnabled()
	{
		base.OnEnabled();

		if ( !Scene.IsEditor )
		{
			// Start eye angles from our world rotation (yaw only)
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

		UpdateEyeAngles();       // mouse look
		UpdateEyeTransform();    // compute eye world position
		UpdateCameraPosition();  // move the scene camera
		UpdateBodyVisibility();  // hide body in first person
	}

	protected override void OnFixedUpdate()
	{
		if ( Controller == null || IsProxy ) return;

		// Keep body rotation zeroed; all look comes from EyeAngles
		WorldRotation = Rotation.Identity;

		var input = Input.AnalogMove;
		// Use the yaw of EyeAngles so movement is camera-relative
		var yawRot = Rotation.FromYaw( EyeAngles.yaw );
		var wishDir = (yawRot * new Vector3( input.x, input.y, 0f )).Normal;
		bool hasInput = !wishDir.IsNearlyZero();

		// ── 1. Friction ───────────────────────────────────────────────────
		ApplyFriction( hasInput );

		// ── 2. Acceleration ───────────────────────────────────────────────
		ApplyAcceleration( wishDir, hasInput );

		// ── 3. Jump ───────────────────────────────────────────────────────
		ApplyJump();

		// 4. Gravity
		ApplyGravity();

		// ── 4. Move ───────────────────────────────────────────────────────
		Controller.Move();
		//Log.Info( "Final velocity : " + Controller.Velocity);
	}

	private void ApplyJump()
	{
		if ( Controller.IsOnGround && Input.Pressed( "Jump" ) )
		{
			Log.Info( "Jumping with strength : " + JumpStrength );
			Controller.Punch( Vector3.Up * JumpStrength );
		}
	}

	private void ApplyAcceleration( Vector3 wishDir, bool hasInput )
	{
		if ( hasInput )
		{
			_accelTime = MathX.Clamp( _accelTime + Time.Delta, 0f, 1f );
			float curve = AccelerationCurve.Evaluate( _accelTime );
			float accelFrame = GroundAcceleration * curve;

			float currentInWish = Vector3.Dot( Controller.Velocity, wishDir );
			//Log.Info( "Current in wish : " + currentInWish );
			float addSpeed = accelFrame * Time.Delta * (MaxSpeed - currentInWish);

			if ( addSpeed > 0f )
			{
				Controller.Velocity += wishDir * addSpeed;
				var hz = Controller.Velocity.WithZ( 0f );        
				hz = hz.ClampLength( MaxSpeed );                
				Controller.Velocity = hz.WithZ( Controller.Velocity.z );
			}
		}
		else
		{
			_accelTime = 0f;
		}
	}

	private void ApplyFriction( bool hasInput )
	{
		if ( Controller.IsOnGround && Controller.Velocity.Length > 0.1f )
		{
			float speedPct = Controller.Velocity.Length / MaxSpeed;
			float friction = hasInput
				? 0.5f
				: FrictionCurve.Evaluate( speedPct ) * 2.0f;

			Controller.ApplyFriction( friction );
		}
		else if ( Controller.Velocity.Length <= 0.1f )
		{
			Controller.Velocity = Vector3.Zero;
		}
	}

	private void ApplyGravity()
	{
		if ( !Controller.IsOnGround )
		{
			float scale = Controller.Velocity.z < 0f ? FallGravityScale : RiseGravityScale;
			Controller.Velocity += Scene.PhysicsWorld.Gravity * scale * Time.Delta;
		}
		else
		{
			Controller.Velocity = Controller.Velocity.WithZ( 0f );
		}
	}

	// ── Camera helpers (ported 1-to-1 from PlayerController) ──────────────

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
		// Eye sits near the top of the capsule
		float eyeHeight = (Controller?.Height ?? 72f) - EyeDistanceFromTop;
		var worldEyePos = WorldPosition + Vector3.Up * eyeHeight;

		EyeTransform = new Transform( worldEyePos, EyeAngles.ToRotation() );
	}

	private void UpdateCameraPosition()
	{
		if ( _camera == null ) return;

		// Toggle first / third person
		if ( !string.IsNullOrWhiteSpace( ToggleCameraModeButton ) &&
			Input.Pressed( ToggleCameraModeButton ) )
		{
			ThirdPerson = !ThirdPerson;
			_cameraDistance = 20f;
		}

		Rotation rot = EyeTransform.Rotation;
		Vector3 from = EyeTransform.Position;

		// Smooth vertical eye bob when grounded (matches original)
		if ( Controller != null && Controller.IsOnGround && _eyeZ != 0f )
			from.z = _eyeZ.LerpTo( from.z, Time.Delta * 50f );

		_eyeZ = from.z;

		if ( ThirdPerson )
		{
			// Desired offset behind/above the player
			var offset = rot.Forward * -CameraOffset.x
					   + rot.Up * CameraOffset.z
					   + rot.Right * CameraOffset.y;

			// Sweep a small sphere so the camera doesn't clip into walls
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

		// Make sure the camera excludes the "viewer" tag
		if ( _camera != null && !_camera.RenderExcludeTags.Contains( "viewer" ) )
			_camera.RenderExcludeTags.Add( "viewer" );
	}
}
