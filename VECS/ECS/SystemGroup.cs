using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace VECS.ECS
{
    [Flags]
    public enum WorldSystemFilterFlags : uint
    {
        Default = 1 << 0,

        LocalSimulation = 1 << 8,

        ServerSimulation = 1 << 9,

        ClientSimulation = 1 << 10,
        All = ~0u
    }
    internal static class TypeManager
    {
        public enum SystemAttributeKind
        {
            /// <summary>
            /// <see cref="UpdateBeforeAttribute"/>
            /// </summary>
            UpdateBefore,

            /// <summary>
            /// <see cref="UpdateAfterAttribute"/>
            /// </summary>
            UpdateAfter,

            /// <summary>
            /// <see cref="CreateBeforeAttribute"/>
            /// </summary>
            CreateBefore,

            /// <summary>
            /// <see cref="CreateAfterAttribute"/>
            /// </summary>
            CreateAfter,

            /// <summary>
            /// <see cref="UpdateInGroupAttribute"/>
            /// </summary>
            UpdateInGroup,
        }

        public struct SystemAttribute
        {
            internal const int kOrderFirstFlag = 1;
            internal const int kOrderLastFlag = 1 << 1;
            internal SystemAttributeKind Kind;

            public int TargetSystemTypeIndex;
            internal int Flags;

            public readonly bool ShouldOrderFirst => Flags == kOrderFirstFlag;

            public readonly bool ShouldOrderLast => Flags == kOrderLastFlag;
        }

        internal struct SystemTypeInfo
        {
            public int TypeIndex;
            public int Size;
            public long Hash;
            public bool IsSystemGroup;
            public WorldSystemFilterFlags FilterFlags;
            public int SystemAttributeStartIndex;
            public int SystemAttributeCount;

            public SystemTypeInfo(int typeIndex, int size, long hash, bool isSystemGroup, WorldSystemFilterFlags filterFlags, int systemAttributeStartIndex, int systemAttributeCount)
            {
                TypeIndex = typeIndex;
                Size = size;
                Hash = hash;
                IsSystemGroup = isSystemGroup;
                FilterFlags = filterFlags;
                SystemAttributeStartIndex = systemAttributeStartIndex;
                SystemAttributeCount = systemAttributeCount;
            }
        }


        private static readonly List<Type> _systemTypes = [];
        private static readonly List<string> _systemTypeNames = [];
        private static readonly List<SystemTypeInfo> _systemTypeInfos = [];
        private static readonly List<SystemAttribute> _systemAttributes = [];
        private static readonly HashSet<int> _systemGroupTypes = [];
        private static readonly Dictionary<Type, int> _systemTypeToIndex = [];

        private static int _systemCount = 0;

        internal static void InitializeAllSystemTypes()
        {
            var visitedSystemGroupsSet = new HashSet<Type>(32);
            foreach (var systemType in GetTypesDerivedFrom(typeof(SystemBase)))
            {
                if (systemType.IsAbstract || systemType.ContainsGenericParameters) continue;

                var name = systemType.FullName;
                var size = -1;
                var hash  = systemType.GUID.GetHashCode();
                var isSystemGroup = systemType.IsSubclassOf(typeof(SystemGroup));
             

                var filterFlags = MakeWorldFilterFlags(systemType, ref visitedSystemGroupsSet);

                AddSystemTypeToTables(systemType, name, size, hash, isSystemGroup, filterFlags);
            }

            for (int i = 1; i < _systemCount; i++)
            {
                AddSystemAttributesToTable(GetSystemType(i));
            }
        }

        private static void AddSystemAttributesToTable(Type systemType)
        {
            int j = 0;
            var systemTypeIndex = GetSystemTypeIndex(systemType);
            var temp = _systemTypeInfos[systemTypeIndex];
            temp.SystemAttributeStartIndex = _systemAttributes.Count;
            _systemTypeInfos[systemTypeIndex] = temp;

            foreach(var attributeType in new[] { typeof(UpdateBeforeAttribute), typeof(UpdateAfterAttribute), typeof(CreateAfterAttribute), typeof(CreateBeforeAttribute), typeof(UpdateInGroupAttribute) })
            {
                var attrKind = (SystemAttributeKind)j;
                j++;
                var objArray = systemType.GetCustomAttributes(attributeType, true);

                if (objArray.Length == 0) continue;

                if (attrKind == SystemAttributeKind.CreateAfter)
                {
                    for (int i = 0; i < objArray.Length; i++)
                    {
                        var createAfter = objArray[i] as CreateAfterAttribute;
                        _systemAttributes.Add(new SystemAttribute
                        {
                            Kind = attrKind,
                            TargetSystemTypeIndex = IsSystemType(createAfter.SystemType) ? GetSystemTypeIndex(createAfter.SystemType) : -1
                        });
                    }
                }

                if(attrKind == SystemAttributeKind.CreateBefore)
                {
                    for (int i = 0; i < objArray.Length; i++)
                    {
                        var createBefore = objArray[i] as CreateBeforeAttribute;

                        _systemAttributes.Add(new SystemAttribute
                        {
                            Kind = attrKind,
                            TargetSystemTypeIndex = IsSystemType(createBefore.SystemType) ? GetSystemTypeIndex(createBefore.SystemType) : -1
                        });
                    }
                }

                if (attrKind == SystemAttributeKind.UpdateAfter)
                {
                    for (int i = 0; i < objArray.Length; i++)
                    {
                        var updateAfter = objArray[i] as UpdateAfterAttribute;

                        _systemAttributes.Add(new SystemAttribute
                        {
                            Kind = attrKind,
                            TargetSystemTypeIndex = IsSystemType(updateAfter.SystemType) ? GetSystemTypeIndex(updateAfter.SystemType) : -1
                        });
                    }
                }

                if (attrKind == SystemAttributeKind.UpdateBefore)
                {
                    for (int i = 0; i < objArray.Length; i++)
                    {
                        var updateBefore = objArray[i] as UpdateBeforeAttribute;

                        _systemAttributes.Add(new SystemAttribute
                        {
                            Kind = attrKind,
                            TargetSystemTypeIndex = IsSystemType(updateBefore.SystemType) ? GetSystemTypeIndex(updateBefore.SystemType) : -1
                        });
                    }
                }

                if (attrKind == SystemAttributeKind.UpdateInGroup)
                {
                    for (int i = 0; i < objArray.Length; i++)
                    {
                        var updateInGroup = objArray[i] as UpdateInGroupAttribute;

                        int flags = 0;

                        if (updateInGroup.OrderFirst) flags |= SystemAttribute.kOrderFirstFlag;
                        if (updateInGroup.OrderLast) flags |= SystemAttribute.kOrderLastFlag;

                        var typeIndex = GetSystemTypeIndexNoThrow(updateInGroup.GroupType);
                        var isGroup = typeIndex != -1 && _systemGroupTypes.Contains( typeIndex);

                        _systemAttributes.Add(new SystemAttribute
                        {
                            Kind = attrKind,
                            TargetSystemTypeIndex = isGroup ? typeIndex : -1,
                            Flags = flags
                        });
                    }
                }
            }

            var temp1 = _systemTypeInfos[systemTypeIndex];
            temp1.SystemAttributeCount = _systemAttributes.Count - _systemTypeInfos[systemTypeIndex].SystemAttributeStartIndex;
            _systemTypeInfos[systemTypeIndex] = temp1;
        }

        internal static void AddSystemTypeToTables(Type type, string typeName, int typeSize, long typeHash, bool isSystemGroup, WorldSystemFilterFlags filterFlags)
        {
            if (type != null && _systemTypeToIndex.ContainsKey(type)) return;

            int systemIndex = _systemCount++;

            if (type != null)
            {
                _systemTypeToIndex.Add(type, systemIndex);
            }

            _systemTypes.Add(type);

            var typeInfo = new SystemTypeInfo(systemIndex, typeSize, typeHash, isSystemGroup, filterFlags, -1, -1);
            _systemTypeInfos.Add(typeInfo);
            _systemTypeNames.Add(typeName);
        }

        internal static IEnumerable<Type> GetTypesDerivedFrom(Type type)
        {
            var types = new List<Type>();
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    var assemblyTypes = assembly.GetTypes();
                    foreach (var t in assemblyTypes)
                    {
                        if (type.IsAssignableFrom(t))
                            types.Add(t);
                    }
                }
                catch (ReflectionTypeLoadException e)
                {
                    foreach (var t in e.Types)
                    {
                        if (t != null && type.IsAssignableFrom(t))
                            types.Add(t);
                    }

                    Console.WriteLine($"DefaultWorldInitialization failed loading assembly: {(assembly.IsDynamic ? assembly.ToString() : assembly.Location)}");
                }
            }
            return types;
        }

        private static WorldSystemFilterFlags MakeWorldFilterFlags(Type type, ref HashSet<Type> visitedSystemGroupsSet)
        {
            WorldSystemFilterFlags systemFlags = WorldSystemFilterFlags.Default;
            
            if ((systemFlags & WorldSystemFilterFlags.Default) != 0)
            {
                systemFlags &= ~WorldSystemFilterFlags.Default;
                visitedSystemGroupsSet.Clear();
                systemFlags |= GetParentGroupDefaultFilterFlags(type, ref visitedSystemGroupsSet);
            }

            return systemFlags;
        }

        private static WorldSystemFilterFlags GetParentGroupDefaultFilterFlags(Type type, ref HashSet<Type> visitedSystemGroupsSet)
        {
            if (!Attribute.IsDefined(type, typeof(UpdateInGroupAttribute), true))
            {
                // Fall back default
                return WorldSystemFilterFlags.LocalSimulation | WorldSystemFilterFlags.ServerSimulation | WorldSystemFilterFlags.ClientSimulation;
            }
            var attributes = type.GetCustomAttributes<UpdateInGroupAttribute>(true);
            WorldSystemFilterFlags systemFlags = default;
            foreach (var uig in attributes)
            {
                var groupType = ((UpdateInGroupAttribute)uig).GroupType;
                if (!visitedSystemGroupsSet.Add(groupType))
                {
                    StringBuilder sb = new();
                    sb.Append("The following systems form a cycle in their UpdateInGroup attributes: ");
                    foreach (var gt in visitedSystemGroupsSet)
                        sb.Append($"{gt} ");
                    throw new InvalidOperationException(sb.ToString());
                }
                var groupFlags = WorldSystemFilterFlags.Default;

                if ((groupFlags & WorldSystemFilterFlags.Default) != 0)
                {
                    groupFlags &= ~WorldSystemFilterFlags.Default;
                    groupFlags |= GetParentGroupDefaultFilterFlags(groupType, ref visitedSystemGroupsSet);
                }
                systemFlags |= groupFlags;
            }
            return systemFlags;
        }

        internal static SystemAttribute[] GetSystemAttributes(int systemTypeIndex, SystemAttributeKind kind)
        {
            if (IsSystemTypeIndex(systemTypeIndex))
            {
                var info = _systemTypeInfos[systemTypeIndex];
                var startingIndex = info.SystemAttributeStartIndex;
                var numAttributes = Math.Max(0, info.SystemAttributeCount);

                var ret = new List<SystemAttribute>(numAttributes);

                for (int i = startingIndex; i < startingIndex + numAttributes; i++)
                {
                    var attr = _systemAttributes[i];
                    if(attr.Kind == kind)
                    {
                        ret.Add(attr);
                    }
                }

                return [.. ret];
            }
            else
            {
                Console.WriteLine($"System type index {systemTypeIndex} is not valid, returning empty attribute list.");
                return [];
            }
        }

        private static Type GetAttributeKindType(SystemAttributeKind attrType)
        {
            return attrType switch
            {
                SystemAttributeKind.UpdateBefore => typeof(UpdateBeforeAttribute),
                SystemAttributeKind.UpdateAfter => typeof(UpdateAfterAttribute),
                SystemAttributeKind.UpdateInGroup => typeof(UpdateInGroupAttribute),
                _ => null,
            };
        }

        private static bool IsSystemTypeIndex(int systemTypeIndex)
        {
            return systemTypeIndex >= 0 && systemTypeIndex < _systemCount;
        }

        internal static Attribute[] GetSystemAttributes(Type systemType, Type attributeType)
        {
            var objArr = systemType.GetCustomAttributes(attributeType, true);
            Attribute[] attributes = new Attribute[objArr.Length];
            for (int i = 0; i < objArr.Length; i++)
            {
                attributes[i] = objArr[i] as Attribute;
            }

            return attributes;
        }

        internal static bool IsSystemType(Type targetType)
        {
            return _systemTypes.Contains(targetType);
        }

        internal static string GetSystemName(int v)
        {
            return GetSystemType(v).FullName;
        }

        internal static long GetSystemTypeHash(int systemTypeIndex)
        {
            return GetSystemType(systemTypeIndex).GetHashCode();
        }

        internal static Type GetSystemType(int systemTypeIndex)
        {
            if (IsSystemTypeIndex(systemTypeIndex))
            {
                return _systemTypes[systemTypeIndex];
            }
            return null;
        }

        internal static int GetSystemTypeIndex(Type targetType)
        {
            if(!_systemTypeToIndex.TryGetValue(targetType, out var index))
            {
                throw new KeyNotFoundException();
            }
            return index;
        }
        internal static int GetSystemTypeIndexNoThrow(Type type)
        {
            if (type == null)
                return 0;

            if (_systemTypeToIndex.TryGetValue(type, out int res))
                return res;
            else
                return -1;
        }
        internal static bool IsSystemAGroup(Type groupType)
        {
            return _systemTypeToIndex.ContainsKey(groupType);
        }
    }


    internal class SystemSorter
    {
        private struct Heap
        {
            private readonly TypeHeapElement[] _elements;
            private int _size;
            private readonly int _capacity;
            private static readonly int BaseIndex = 1;

            public Heap(int capacity)
            {
                _capacity = capacity;
                _size = 0;
                var initialCapacity = capacity + BaseIndex;
                _elements = new TypeHeapElement[initialCapacity];
            }

            public readonly bool Empty => _size <= 0;

            public void Insert(TypeHeapElement e)
            {
                if (_size >= _capacity)
                {
                    throw new InvalidOperationException($"Attempted to Insert() to a full heap.");
                }
                var i = BaseIndex + _size++;
                while (i > BaseIndex)
                {
                    var parent = i / 2;

                    if (e.CompareTo(_elements[parent]) > 0)
                    {
                        break;
                    }

                    _elements[i] = _elements[parent];
                    i = parent;
                }

                _elements[i] = e;
            }

            public readonly TypeHeapElement Peek()
            {
                if (Empty)
                {
                    throw new InvalidOperationException($"Attempted to Peek() an empty heap.");
                }
                return _elements[BaseIndex];
            }

            public TypeHeapElement Extract()
            {
                if (Empty)
                {
                    throw new InvalidOperationException($"Attempted to Extract() from an empty heap.");
                }
                var top = _elements[BaseIndex];
                _elements[BaseIndex] = _elements[_size--];
                if (!Empty)
                {
                    Heapify(BaseIndex);
                }

                return top;
            }

            private readonly void Heapify(int i)
            {
                var val = _elements[i];
                while (i <= _size / 2)
                {
                    var child = 2 * i;
                    if (child < _size && _elements[child + 1].CompareTo(_elements[child]) < 0)
                    {
                        child++;
                    }

                    if (val.CompareTo(_elements[child]) < 0)
                    {
                        break;
                    }

                    _elements[i] = _elements[child];
                    i = child;
                }

                _elements[i] = val;
            }
        }

        public struct TypeHeapElement : IComparable<TypeHeapElement>
        {
            private readonly int systemTypeIndex;
            private readonly long systemTypeHash;
            public int unsortedIndex;

            public TypeHeapElement(int index, int _systemTypeIndex)
            {
                unsortedIndex = index;
                systemTypeIndex = _systemTypeIndex;
                systemTypeHash = TypeManager.GetSystemTypeHash(systemTypeIndex);
            }

            public readonly int CompareTo(TypeHeapElement other)
            {
                var cmp = systemTypeHash.CompareTo(other.systemTypeHash);
                return cmp != 0 ? cmp : unsortedIndex.CompareTo(other.unsortedIndex);
            }
        }

        internal static int LookupSystemElement(int typeIndex, Dictionary<int, int> lookupDictionary)
        {
            return lookupDictionary.TryGetValue(typeIndex, out int value) ? value : -1;
        }

        internal struct SystemElement
        {
            public int SystemTypeIndex;
            public UpdateIndex Index;
            public int OrderingBucket; // 0 = OrderFirst, 1 = none, 2 = OrderLast
            public List<int> updateBefore;
            public int nAfter;
        }

        internal static void Sort(SystemElement[] elementsPtr, Dictionary<int, int> lookupDictionary)
        {
            var badTypeIndices = new List<int>(16);

            // Find & validate constraints between systems in the group
            var badTypeIndicesPtr =  badTypeIndices;
            SortInternal(elementsPtr, lookupDictionary, badTypeIndicesPtr);

            if (badTypeIndices.Count > 0)
            {
                string msg = "The following systems form a circular dependency cycle (check their [*Before]/[*After] attributes):\n";

                string newline = "\n";

                for (int i = 0; i < badTypeIndices.Count; i++)
                {
                    string line = "- ";
                    line += TypeManager.GetSystemName(badTypeIndices[i]);
                    msg += line;

                    if (i < badTypeIndices.Count - 1)
                    {
                        msg+=(newline);
                    }
                }

                throw new InvalidOperationException(msg.ToString());
            }
        }

        internal static void SortInternal(SystemElement[] elementsPtr, Dictionary<int, int> lookupDictionary, List<int> badSystemTypeIndices)
        {
            var elements = elementsPtr;
            lookupDictionary.Clear();

            var sortedElements = new SystemElement[elements.Length];

            int nextOutIndex = 0;

            var readySystems = new Heap(elements.Length);

            for (int i = 0; i < elements.Length; ++i)
            {

                if (elements[i].nAfter == 0)
                {
                    readySystems.Insert(new TypeHeapElement(i, elements[i].SystemTypeIndex));
                }
            }

            PopulateSystemElementLookup(lookupDictionary, elements);

            while (!readySystems.Empty)
            {
                var sysIndex = readySystems.Extract().unsortedIndex;
                var elem = elements[sysIndex];

                sortedElements[nextOutIndex++] = new SystemElement
                {
                    SystemTypeIndex = elem.SystemTypeIndex,
                    Index = elem.Index,
                    nAfter = elem.nAfter,
                    updateBefore = elem.updateBefore,
                    OrderingBucket = elem.OrderingBucket

                };
                foreach (var beforeType in elem.updateBefore)
                {
                    int beforeIndex = LookupSystemElement(beforeType, lookupDictionary);
                    if (beforeIndex < 0) throw new Exception("Bug in SortSystemUpdateList(), beforeIndex < 0");
                    if (elements[beforeIndex].nAfter <= 0)
                        throw new Exception("Bug in SortSystemUpdateList(), nAfter <= 0");

                    var element = elements[beforeIndex];
                    element.nAfter--;
                    elements[beforeIndex] = element;
                    if (elements[beforeIndex].nAfter == 0)
                    {
                        readySystems.Insert(new TypeHeapElement(beforeIndex, elements[beforeIndex].SystemTypeIndex));
                    }
                }
                var ele = elements[sysIndex];
                ele.nAfter = -1; // "Remove()"
                elements[sysIndex] = ele;
            }


            if (nextOutIndex < elements.Length)
            {
                var tmp = new HashSet<int>(nextOutIndex);
                for (int i = 0; i < nextOutIndex; i++)
                {
                    tmp.Add(sortedElements[i].SystemTypeIndex);
                }

                for (int i = 0; i < elements.Length; i++)
                {
                    if (!tmp.Contains(elements[i].SystemTypeIndex))
                    {
                        badSystemTypeIndices.Clear();
                        FindExactCycleInSystemGraph(elements[i].SystemTypeIndex, elements, lookupDictionary, badSystemTypeIndices);
                        if (badSystemTypeIndices.Count > 0)
                        {
                            return;
                        }
                    }
                }

                throw new InvalidOperationException(
                    "Internal error: failed sorting systems but also couldn't find a cycle in the system graph. Please report this with Help->Report a bug...");
            }
            else
            {
                sortedElements.CopyTo(elements, 0);
            }
        }

        private static void FindExactCycleInSystemGraph(
            int startingSystemTypeIndex,
            SystemElement[] elements,
            Dictionary<int, int> lookup,
            List<int> finalCycle)
        {
            var indexInList = -1;
            for (int i = 0; i < elements.Length; i++)
            {
                if (elements[i].SystemTypeIndex == startingSystemTypeIndex)
                {
                    indexInList = i;
                    break;
                }
            }

            if (indexInList == -1)
            {
                throw new InvalidOperationException("Internal error starting type index was bad couldn't find it in list");
            }

            var pathSoFarInTypeIndices = new List<int>(16);
            var visitedSoFarTypeIndices = new HashSet<int>(elements.Length);

            var currentSystemTypeIndex = startingSystemTypeIndex;
            var currentIndexInList = indexInList;


            while (visitedSoFarTypeIndices.Count < elements.Length)
            {
                var continueFlag = false;
                for (int i = 0; i < elements[currentIndexInList].updateBefore.Count; i++)
                {
                    var newTypeIndex = elements[currentIndexInList].updateBefore[i];
                    var cycleStart = pathSoFarInTypeIndices.IndexOf(newTypeIndex);

                    if (cycleStart != -1)
                    {
                        pathSoFarInTypeIndices.Add(currentSystemTypeIndex);

                        for (int j = cycleStart; j < pathSoFarInTypeIndices.Count; j++)
                        {
                            finalCycle.Add(pathSoFarInTypeIndices[j]);
                        }

                        return;
                    }

                    if (!visitedSoFarTypeIndices.Contains(newTypeIndex))
                    {
                        pathSoFarInTypeIndices.Add(currentSystemTypeIndex);
                        visitedSoFarTypeIndices.Add(currentSystemTypeIndex);

                        currentSystemTypeIndex = newTypeIndex;
                        currentIndexInList = LookupSystemElement(currentSystemTypeIndex, lookup);

                        continueFlag = true;
                        break;
                    }
                }

                if (continueFlag) continue;

                pathSoFarInTypeIndices.RemoveAt(pathSoFarInTypeIndices.Count - 1);
                currentSystemTypeIndex = pathSoFarInTypeIndices[^1];
                currentIndexInList = LookupSystemElement(currentSystemTypeIndex, lookup);
            }
        }

        private static void PopulateSystemElementLookup(Dictionary<int, int> lookupDictionary, SystemElement[] elements)
        {
            lookupDictionary.EnsureCapacity(elements.Length);
            for (int i = 0; i < elements.Length; ++i)
            {
                lookupDictionary[elements[i].SystemTypeIndex] = i;
            }
        }

        internal static unsafe void WarnAboutAnySystemAttributeBadness(int systemTypeIndex, SystemGroup group)
        {
            var systemType = TypeManager.GetSystemType(systemTypeIndex);
            var updateInGroups =
                TypeManager.GetSystemAttributes(systemType, typeof(UpdateInGroupAttribute));
            Type groupType = null;
            if (group != null)
            {
                groupType = group.GetType();
                UpdateInGroupAttribute groupAttr;
                foreach (var attr in updateInGroups)
                {
                    groupAttr = (UpdateInGroupAttribute)attr;
                    groupType = groupAttr.GroupType;
                    if (!TypeManager.IsSystemType(groupType))
                    {
                        Console.WriteLine(
                            $"Ignoring invalid UpdateInGroup attribute on {systemType} targeting {groupType}, because {groupType} is not a system type.");
                        continue;
                    }

                    if (!TypeManager.IsSystemAGroup(groupType))
                    {
                        Console.WriteLine(
                            $"Ignoring invalid UpdateInGroup attribute on {systemType} targeting {groupType}, because {groupType} is not a SystemGroup.");
                        continue;
                    }

                    if (groupType == systemType)
                    {
                        Console.WriteLine(
                            $"Ignoring invalid UpdateInGroup attribute on {systemType} because a system group cannot be updated inside itself.\n");
                        continue;
                    }

                    if (groupAttr.OrderFirst && groupAttr.OrderLast)
                    {
                        Console.WriteLine(
                            $"Ignoring invalid OrderFirst & OrderLast directives on UpdateInGroup attribute on {systemType} because a system cannot be ordered both first and last in a group.");
                    }
                }
            }

            foreach (var attrType in new[]
                     {
                         typeof(UpdateAfterAttribute),
                         typeof(UpdateBeforeAttribute),
                         typeof(CreateAfterAttribute),
                         typeof(CreateBeforeAttribute)
                     })
            {
                var updates = TypeManager.GetSystemAttributes(systemType, attrType);

                var field = attrType.GetProperty("SystemType");
                foreach (var attr in updates)
                {
                    var targetType = (Type)field.GetValue(attr);

                    if (!TypeManager.IsSystemType(targetType))
                    {
                        Console.WriteLine(
                            $"Ignoring invalid [{attrType}] attribute on {systemType} targeting {targetType}, because {targetType} is not a subclass of ComponentSystemBase and does not implement ISystem");
                        continue;
                    }

                    if (targetType == systemType)
                    {
                        Console.WriteLine(
                            $"Ignoring invalid [{attrType}] attribute on {systemType} because a system cannot be updated or created after or before itself.\n");
                        continue;
                    }

                    if (group != null && attrType.Name.Contains("Update"))
                    {
                        bool foundTargetType = false;
                        for (int i = 0; i < group._managedSystemsToUpdate.Count; i++)
                        {
                            if (group._managedSystemsToUpdate[i].GetType() == targetType)
                            {
                                foundTargetType = true;
                                break;
                            }
                        }
                        if (!foundTargetType)
                        {
                            Console.WriteLine(
                                $"Ignoring invalid [{attrType}] attribute on {systemType} targeting {targetType}.\n" +
                                $"This attribute can only order systems that are members of the same {nameof(SystemGroup)} instance.\n" +
                                $"Make sure that both systems are in the same system group with [UpdateInGroup(typeof({groupType}))],\n" +
                                $"or by manually adding both systems to the same group's update list.");
                            continue;
                        }


                        var groupTypeIndex = TypeManager.GetSystemTypeIndex(groupType);
                        var thisBucket =
                            SystemGroup.ComputeSystemOrdering(systemTypeIndex, groupTypeIndex);

                        var otherBucket =
                            SystemGroup.ComputeSystemOrdering(TypeManager.GetSystemTypeIndex(targetType),
                                groupTypeIndex);
                        if (thisBucket != otherBucket)
                        {
                            Console.WriteLine(
                                $"Ignoring invalid [{attrType}({targetType})] attribute on {systemType} because OrderFirst/OrderLast has higher precedence.");
                            continue;
                        }
                    }
                }
            }
        }


        internal static unsafe void FindConstraints(
            int parentTypeIndex,
            SystemElement[] sysElemsPtr,
            Dictionary<int, int> lookupDictionary,
            TypeManager.SystemAttributeKind afterKind,
            TypeManager.SystemAttributeKind beforeKind,
            HashSet<int> badSystemTypeIndices)
        {
            var sysElems = sysElemsPtr;
            lookupDictionary.Clear();

            PopulateSystemElementLookup(lookupDictionary, sysElems);

            for (int i = 0; i < sysElems.Length; ++i)
            {
                var systemTypeIndex = sysElems[i].SystemTypeIndex;

                var before = TypeManager.GetSystemAttributes(systemTypeIndex, beforeKind);
                var after = TypeManager.GetSystemAttributes(systemTypeIndex, afterKind);

                for (int j = 0; j < before.Length; j++)
                {
                    var attr = before[j];
                    if (CheckBeforeConstraints(parentTypeIndex, attr, systemTypeIndex, out bool warn))
                    {
                        if (warn)
                            badSystemTypeIndices.Add(systemTypeIndex);
                        continue;
                    }

                    int depIndex = LookupSystemElement(attr.TargetSystemTypeIndex, lookupDictionary);
                    if (depIndex < 0)
                    {
                        badSystemTypeIndices.Add(systemTypeIndex);
                        continue;
                    }

                    sysElems[i].updateBefore.Add(attr.TargetSystemTypeIndex);
                    var temp = sysElems[depIndex];
                    temp.nAfter++;
                    sysElems[depIndex] = temp;
                }

                for (int j = 0; j < after.Length; j++)
                {
                    var attr = after[j];
                    if (CheckAfterConstraints(parentTypeIndex, attr, systemTypeIndex, out bool warn))
                    {
                        if (warn)
                            badSystemTypeIndices.Add(systemTypeIndex);
                        continue;
                    }

                    int depIndex = LookupSystemElement(attr.TargetSystemTypeIndex, lookupDictionary);
                    if (depIndex < 0)
                    {
                        badSystemTypeIndices.Add(systemTypeIndex);

                        continue;
                    }

                    sysElems[depIndex].updateBefore.Add(systemTypeIndex);
                    var temp = sysElems[i];
                    temp.nAfter++;
                    sysElems[i] = temp;
                }
            }
        }

        private static bool CheckBeforeConstraints(int parentTypeIndex, TypeManager.SystemAttribute dep, int systemTypeIndex, out bool warn)
        {
            warn = false;
            if (dep.TargetSystemTypeIndex == systemTypeIndex)
            {
                warn = true;
                return true;
            }

            int systemBucket = SystemGroup.ComputeSystemOrdering(systemTypeIndex, parentTypeIndex);
            int depBucket = SystemGroup.ComputeSystemOrdering(dep.TargetSystemTypeIndex, parentTypeIndex);
            if (depBucket > systemBucket)
            {
                // This constraint is redundant, but harmless; it is accounted for by the bucketing order, and can be quietly ignored.
                return true;
            }
            if (depBucket < systemBucket)
            {
                warn = true;
                return true;
            }

            return false;
        }

        private static bool CheckAfterConstraints(int parentTypeIndex, TypeManager.SystemAttribute dep, int systemTypeIndex, out bool warn)
        {
            warn = false;
            if (dep.TargetSystemTypeIndex == systemTypeIndex)
            {
                warn = true;
                return true;
            }

            int systemBucket = SystemGroup.ComputeSystemOrdering(systemTypeIndex, parentTypeIndex);
            int depBucket = SystemGroup.ComputeSystemOrdering(dep.TargetSystemTypeIndex, parentTypeIndex);
            if (depBucket < systemBucket)
            {
                // This constraint is redundant, but harmless; it is accounted for by the bucketing order, and can be quietly ignored.
                return true;
            }
            if (depBucket > systemBucket)
            {
                warn = true;
                return true;
            }

            return false;
        }
    }



    internal readonly struct UpdateIndex
    {
        private readonly ushort Data;

        public readonly bool IsManaged => (Data & 0x8000) != 0;
        public readonly int Index => Data & 0x7fff;

        public UpdateIndex(int index, bool managed)
        {
            Data = (ushort)index;
            Data |= (ushort)((managed ? 1 : 0) << 15);
        }

        public readonly override string ToString()
        {
            return IsManaged ? "Managed: Index " + Index : "UnManaged: Index " + Index;
        }
    }

    public class SystemGroup : SystemBase
    {
        private bool _systemSortDirty = false;
        private bool _EnableSystemSorting = true;
        public bool EnableSystemSorting
        {
            get => _EnableSystemSorting;
            protected set
            {
                if (value && !_EnableSystemSorting)
                {
                    _systemSortDirty = true;
                }
                _EnableSystemSorting = value;
            }
        }
        public bool Created { get; private set; } = false;
        internal List<SystemBase> _managedSystemsToUpdate = [];
        internal List<SystemBase> _managedSystemsToRemove = [];

        internal List<UpdateIndex> _masterUpdateList = [];

        public override void OnCreate(EntityManager entityManager)
        {
            base.OnCreate(entityManager);
            Created = true;
        }

        public override void OnDestroy(EntityManager entityManager)
        {
            base.OnDestroy(entityManager);
            _managedSystemsToUpdate.ForEach(s => s.OnDestroy(entityManager));
            Created = false;
            _managedSystemsToUpdate.Clear();
            _managedSystemsToRemove.Clear();
        }

        private void CheckCreated()
        {
            if (!Created)
                throw new InvalidOperationException($"Group of type {GetType()} has not been created, either the derived class forgot to call base.OnCreate(), or it has been destroyed");
        }

        public void AddSystemToUpdateList(SystemBase system)
        {
            CheckCreated();

            if (system != null)
            {
                if(this == system)
                {
                    throw new ArgumentException($"Can't add {system.GetType().FullName} to its own update list");
                }

                if(_managedSystemsToUpdate.IndexOf(system) >= 0)
                {
                    _managedSystemsToUpdate.Remove(system);
                    return;
                }

                _masterUpdateList.Add(new(_managedSystemsToUpdate.Count, true));
                _managedSystemsToUpdate.Add(system);
                _systemSortDirty = true;
            }
        }

        public void RemoveSystemFromUpdateList(SystemBase system)
        {
            CheckCreated();

            if (_managedSystemsToUpdate.Contains(system) && !_managedSystemsToRemove.Contains(system))
            {
                _systemSortDirty = true;
                _managedSystemsToRemove.Add(system);
            }
        }

        private void RemovePending()
        {
            if (_managedSystemsToRemove.Count > 0)
            {
                foreach (var system in _managedSystemsToRemove)
                {
                    _managedSystemsToUpdate.Remove(system);
                }

                _managedSystemsToRemove.Clear();
            }
        }

        private void RemoveSystemsFromUnsortedUpdateList()
        {
            if (_managedSystemsToRemove.Count <= 0) return;

            int largestID = 0;


            foreach (var managedSystem in _managedSystemsToUpdate)
            {
                largestID = Math.Max(largestID, managedSystem.SystemID);
            }

            var newListIndices = new List<int>(largestID + 1);
            var systemIsRemoved = new List<byte>(largestID + 1);

            foreach (var managedSystem in _managedSystemsToRemove)
            {
                systemIsRemoved[managedSystem.SystemID] = 1;
            }
            var newManagedUpdateList = new List<SystemBase>(_managedSystemsToUpdate.Count);

            // use removed lookup table to determine which systems will be in the new update
            foreach (var managedSystem in _managedSystemsToUpdate)
            {
                var systemID = managedSystem.SystemID;
                if (systemIsRemoved[systemID] == 0)
                {
                    // the new update index will be based on the position in the systems list
                    newListIndices[systemID] = newManagedUpdateList.Count;
                    newManagedUpdateList.Add(managedSystem);
                }
            }

            var newMasterUpdateList = new List<UpdateIndex>(newManagedUpdateList.Count);

            foreach (var updateIndex in _masterUpdateList)
            {
                if (updateIndex.IsManaged)
                {
                    var system = _managedSystemsToUpdate[updateIndex.Index];
                    var systemID = system.SystemID;
                    //use the two lookup tables to determine if and where the new master update list entries go
                    if (systemIsRemoved[systemID] == 0)
                    {
                        newMasterUpdateList.Add(new UpdateIndex(newListIndices[systemID], true));
                    }
                }
            }

            _managedSystemsToUpdate = newManagedUpdateList;
            _managedSystemsToRemove.Clear();
            _masterUpdateList = newMasterUpdateList;
        }

        private void RecursiveUpdate()
        {
            if (!EnableSystemSorting)
            {
                RemoveSystemsFromUnsortedUpdateList();
            }
            else if (_systemSortDirty)
            {
                GenerateMasterUpdateList();
            }
            _systemSortDirty = false;

            foreach (var system in _managedSystemsToUpdate)
            {
                if (system is SystemGroup childGroup)
                {
                    childGroup.RecursiveUpdate();
                }
            }
        }

        private void GenerateMasterUpdateList()
        {
            RemovePending();

            int groupTypeIndex = SystemTypeIndex;

            var numElements = _managedSystemsToUpdate.Count;

            var allElements = new SystemSorter.SystemElement[numElements];

            var systemsPerBucket = new int[3];
            for (int i = 0; i < _managedSystemsToUpdate.Count; i++)
            {
                var system = _managedSystemsToUpdate[i];
                var systemTypeIndex = system.SystemTypeIndex;
                int orderingBucket = ComputeSystemOrdering(systemTypeIndex, groupTypeIndex);
                allElements[i] = new SystemSorter.SystemElement
                {
                    SystemTypeIndex = systemTypeIndex,
                    Index = new UpdateIndex(i, true),
                    OrderingBucket = orderingBucket,
                    updateBefore = new List<int>(16),
                    nAfter = 0,
                };
                systemsPerBucket[orderingBucket]++;
            }

            var lookupDictionary = new Dictionary<int, int>(16);
            var badTypeIndices = new HashSet<int>(16);

            SystemSorter.FindConstraints(groupTypeIndex,
                 allElements,
                lookupDictionary,
                TypeManager.SystemAttributeKind.UpdateAfter,
                TypeManager.SystemAttributeKind.UpdateBefore,
                badTypeIndices);

            if (badTypeIndices.Count > 0)
            {
                foreach (var badTypeIndex in badTypeIndices)
                {
                    SystemSorter.WarnAboutAnySystemAttributeBadness(badTypeIndex, this);
                }
            }

            badTypeIndices.Clear();

            var elementBuckets = new[]
            {
                new SystemSorter.SystemElement[systemsPerBucket[0]],
                new SystemSorter.SystemElement[systemsPerBucket[1]],
                new SystemSorter.SystemElement[systemsPerBucket[2]],
            };

            var nextBucketIndex = new int[3];

            for (int i = 0; i < allElements.Length; ++i)
            {
                int bucket = allElements[i].OrderingBucket;
                int index = nextBucketIndex[bucket]++;
                elementBuckets[bucket][index] = allElements[i];
            }


            for (int i = 0; i < 3; ++i)
            {
                if (elementBuckets[i].Length > 0)
                {
                    var systemElements = elementBuckets[i];
                    SystemSorter.Sort(systemElements, lookupDictionary);
                }
            }

            var oldSystems = _managedSystemsToUpdate;
            _managedSystemsToUpdate = new List<SystemBase>(oldSystems.Count);
            for (int i = 0; i < 3; ++i)
            {
                foreach (var e in elementBuckets[i])
                {
                    var index = e.Index;
                    if (index.IsManaged)
                    {
                        _managedSystemsToUpdate.Add(oldSystems[index.Index]);
                    }
                }
            }

            _masterUpdateList.Clear();
            _masterUpdateList.Capacity = allElements.Length;

            int managedIndex = 0;
            for (int i = 0; i < 3; ++i)
            {
                foreach (var e in elementBuckets[i])
                {
                    if (e.Index.IsManaged)
                    {
                        _masterUpdateList.Add(new UpdateIndex(managedIndex++, true));
                    }
                    else
                    {
                        _masterUpdateList.Add(e.Index);
                    }
                }
            }
        }

        internal static int ComputeSystemOrdering(int sysType, int ourTypeIndex)
        {
            if (ourTypeIndex == -1 || sysType == -1)
                return 1;

            var attributes = TypeManager.GetSystemAttributes(sysType, TypeManager.SystemAttributeKind.UpdateInGroup);
            for (int i = 0; i < attributes.Length; i++)
            {
                var attr = attributes[i];

                if (attr.TargetSystemTypeIndex == ourTypeIndex)
                {
                    if ((attr.Flags & TypeManager.SystemAttribute.kOrderFirstFlag) != 0)
                    {
                        return 0;
                    }

                    if ((attr.Flags & TypeManager.SystemAttribute.kOrderLastFlag) != 0)
                    {
                        return 2;
                    }
                }
            }

            return 1;
        }

        /// <summary>
        /// Update the component system's sort order.
        /// </summary>
        public void SortSystems()
        {
            CheckCreated();

            RecursiveUpdate();
        }

        public override void OnFixedUpdate(EntityManager entityManager)
        {
            _managedSystemsToUpdate.ForEach(s => s.OnFixedUpdate(entityManager));
        }

        public override void OnPostFixedUpdate(EntityManager entityManager)
        {
            _managedSystemsToUpdate.ForEach(s => s.OnPostFixedUpdate(entityManager));
        }

        public override void OnUpdate(EntityManager entityManager)
        {
            _managedSystemsToUpdate.ForEach(s => s.OnUpdate(entityManager));
        }

        public override void OnPostUpdate(EntityManager entityManager)
        {
            _managedSystemsToUpdate.ForEach(s => s.OnPostUpdate(entityManager));
        }

        public override void OnPrePresent(EntityManager entityManager)
        {
            _managedSystemsToUpdate.ForEach(s => s.OnPrePresent(entityManager));
        }
    }
}
